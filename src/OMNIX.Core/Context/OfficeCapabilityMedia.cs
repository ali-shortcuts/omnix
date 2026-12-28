using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Security;
using OMNIX.Core.Logging;
using Excel = Microsoft.Office.Interop.Excel;
using Word = Microsoft.Office.Interop.Word;
using Ppt = Microsoft.Office.Interop.PowerPoint;
using Office = Microsoft.Office.Core;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Pure argument validation for the media/analysis capabilities in
    /// <see cref="OfficeCapabilityMedia"/>. No COM, no file-system access except where a
    /// method explicitly says so, so the coordinator can unit-test every rule directly.
    /// </summary>
    public static class OfficeCapabilityInputValidation
    {
        public const long MaxPictureBytes = 20L * 1024 * 1024;
        public const int MaxChartCategories = 24;
        public const int MaxChartSeries = 6;
        public const int MaxPivotFields = 12;

        private static readonly HashSet<string> PictureExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".emf", ".wmf", ".svg" };

        /// <summary>
        /// Validates the shape of a picture path only (not existence). Local rooted paths with a
        /// raster/vector image extension; URLs, UNC/network paths, executables and NTFS alternate
        /// data streams are rejected so a model can never turn picture insertion into arbitrary
        /// file/network access.
        /// </summary>
        public static string ValidatePicturePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required for picture.insert.");
            string p = path.Trim();
            // Structural rules (UNC/device/ADS/traversal/reserved names) live in
            // PathPolicy so they are unit-tested without COM; see docs/SECURITY.md.
            string structural = PathPolicy.ValidateModelLocalPath(p);
            if (structural != null) throw new ArgumentException(structural);
            string ext = Path.GetExtension(p);
            if (ext.Length == 0 || !PictureExtensions.Contains(ext))
                throw new ArgumentException("Unsupported picture type '" + ext + "'. Allowed: png, jpg, jpeg, gif, bmp, tif, tiff, emf, wmf, svg.");
            return p;
        }

        public static void ValidatePictureFile(string path, bool exists, long lengthBytes)
        {
            ValidatePicturePath(path);
            if (!exists) throw new ArgumentException("Picture file does not exist: " + path);
            if (lengthBytes <= 0) throw new ArgumentException("Picture file is empty: " + path);
            if (lengthBytes > MaxPictureBytes)
                throw new ArgumentException("Picture file is " + lengthBytes + " bytes; the limit is " + MaxPictureBytes + " bytes (20 MB).");
            // Content must match the extension (renamed non-images and
            // active/external-reference SVG never reach an Office parser),
            // and a symlink/junction must not redirect the read outside
            // the path the user confirmed.
            var info = new FileInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Picture path is a link/junction; use the real local file path.");
            // SVG is text: script/external references can hide past any
            // head window (comment padding), so validate the whole file
            // (already capped at 20 MB above). Raster formats only need
            // their signature head.
            bool isSvg = string.Equals(Path.GetExtension(path), ".svg",
                StringComparison.OrdinalIgnoreCase);
            byte[] head = new byte[isSvg
                ? (int)Math.Min(lengthBytes, MaxPictureBytes)
                : PictureContentPolicy.HeadBytes];
            int read = 0;
            using (var stream = new FileStream(path, FileMode.Open,
                       FileAccess.Read, FileShare.Read))
            {
                int chunk;
                while (read < head.Length &&
                       (chunk = stream.Read(head, read, head.Length - read)) > 0)
                    read += chunk;
            }
            if (read < head.Length) Array.Resize(ref head, read);
            string contentError = PictureContentPolicy.Validate(path, head);
            if (contentError != null) throw new ArgumentException(contentError);
        }

        public sealed class ChartSeriesSpec
        {
            public string Name;
            public double[] Values;
        }

        public sealed class ChartSpec
        {
            public string Type;
            public string Title;
            public string[] Categories;
            public ChartSeriesSpec[] Series;
        }

        /// <summary>Validates chart.insert arguments (Word/PowerPoint). Scatter is excluded on
        /// purpose: it needs XY semantics this category/series shape cannot express honestly.</summary>
        public static ChartSpec ValidateChart(JObject a)
        {
            string type = CapabilityArgs.S(a, "type", "column").Trim().ToLowerInvariant();
            if (type != "column" && type != "bar" && type != "line" && type != "pie" && type != "area")
                throw new ArgumentException("type must be column, bar, line, pie or area.");
            string title = CapabilityArgs.S(a, "title", "").Trim();
            if (title.Length > 200 || title.Any(char.IsControl)) throw new ArgumentException("title must be at most 200 characters with no control characters.");

            var cats = a["categories"] as JArray;
            if (cats == null || cats.Count < 1 || cats.Count > MaxChartCategories)
                throw new ArgumentException("categories must be an array of 1.." + MaxChartCategories + " labels.");
            var categories = new string[cats.Count];
            for (int i = 0; i < cats.Count; i++)
            {
                // Composite tokens stringified to JSON text labels.
                if (cats[i] == null ||
                    (cats[i].Type != JTokenType.String &&
                     cats[i].Type != JTokenType.Integer &&
                     cats[i].Type != JTokenType.Float))
                    throw new ArgumentException(
                        "categories must be text labels (strings or numbers).");
                categories[i] = cats[i].ToString().Trim();
                if (categories[i].Length == 0 || categories[i].Length > 80 || categories[i].Any(char.IsControl))
                    throw new ArgumentException("Each category label must be 1..80 characters.");
            }

            var seriesArray = a["series"] as JArray;
            if (seriesArray == null || seriesArray.Count < 1 || seriesArray.Count > MaxChartSeries)
                throw new ArgumentException("series must be an array of 1.." + MaxChartSeries + " series.");
            if (type == "pie" && seriesArray.Count != 1)
                throw new ArgumentException("A pie chart takes exactly one series.");

            var series = new ChartSeriesSpec[seriesArray.Count];
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < seriesArray.Count; i++)
            {
                var item = seriesArray[i] as JObject;
                if (item == null) throw new ArgumentException("Each series must be an object {name, values}.");
                string name = CapabilityArgs.S(item, "name", "").Trim();
                if (name.Length == 0 || name.Length > 80 || name.Any(char.IsControl))
                    throw new ArgumentException("Each series name must be 1..80 characters.");
                if (!names.Add(name)) throw new ArgumentException("Duplicate series name: " + name);
                var values = item["values"] as JArray;
                if (values == null || values.Count != categories.Length)
                    throw new ArgumentException("Series '" + name + "' must have exactly " + categories.Length + " values (one per category).");
                var numbers = new double[values.Count];
                for (int j = 0; j < values.Count; j++)
                {
                    double v;
                    if (!HostGuards.TryParseDoubleArg(values[j].ToString(), out v)
                        || double.IsNaN(v) || double.IsInfinity(v))
                        throw new ArgumentException("Series '" + name + "' value " + (j + 1) + " is not a finite number.");
                    numbers[j] = v;
                }
                series[i] = new ChartSeriesSpec { Name = name, Values = numbers };
            }
            return new ChartSpec { Type = type, Title = title, Categories = categories, Series = series };
        }

        public sealed class PivotValueSpec
        {
            public string Field;
            public string Function;
        }

        public sealed class PivotSpec
        {
            public string Name;
            public string[] RowFields;
            public string[] ColumnFields;
            public string[] FilterFields;
            public PivotValueSpec[] ValueFields;
            public string Style;
        }

        private static string[] FieldList(JObject a, string key)
        {
            var arr = a[key] as JArray;
            if (arr == null) return new string[0];
            if (arr.Count > MaxPivotFields) throw new ArgumentException(key + " allows at most " + MaxPivotFields + " fields.");
            var result = new List<string>();
            foreach (var token in arr)
            {
                string field = (token == null ? "" : token.ToString()).Trim();
                if (field.Length == 0 || field.Length > 255)
                    throw new ArgumentException(key + " entries must be field (header) names of 1..255 characters.");
                if (result.Any(x => string.Equals(x, field, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Duplicate field in " + key + ": " + field);
                result.Add(field);
            }
            return result.ToArray();
        }

        /// <summary>Validates pivot.create field layout. Field existence against the actual
        /// source headers is checked against COM at apply time.</summary>
        public static PivotSpec ValidatePivot(JObject a)
        {
            string name = CapabilityArgs.S(a, "name", "").Trim();
            if (name.Length == 0 || name.Length > 255 || name.IndexOfAny(new[] { '[', ']', '\'', '!' }) >= 0 ||
                name.Any(char.IsControl))
                throw new ArgumentException("name is required (max 255 characters, no [ ] ' ! or control characters).");
            var rows = FieldList(a, "rowFields");
            var cols = FieldList(a, "columnFields");
            var filters = FieldList(a, "filterFields");
            if (rows.Length + cols.Length < 1)
                throw new ArgumentException("pivot.create needs at least one rowFields or columnFields entry.");

            var valuesArray = a["valueFields"] as JArray;
            if (valuesArray == null || valuesArray.Count < 1 || valuesArray.Count > 5)
                throw new ArgumentException("valueFields must be an array of 1..5 entries {field, function}.");
            var values = new PivotValueSpec[valuesArray.Count];
            for (int i = 0; i < valuesArray.Count; i++)
            {
                var item = valuesArray[i] as JObject;
                string field, function;
                if (item != null)
                {
                    field = CapabilityArgs.S(item, "field", "").Trim();
                    function = CapabilityArgs.S(item, "function", "sum").Trim().ToLowerInvariant();
                }
                else
                {
                    field = valuesArray[i].ToString().Trim();
                    function = "sum";
                }
                if (field.Length == 0 || field.Length > 255)
                    throw new ArgumentException("Each valueFields entry needs a field name of 1..255 characters.");
                if (function != "sum" && function != "count" && function != "average"
                    && function != "max" && function != "min" && function != "product")
                    throw new ArgumentException("valueFields function must be sum, count, average, max, min or product.");
                values[i] = new PivotValueSpec { Field = field, Function = function };
            }

            int total = rows.Length + cols.Length + filters.Length + values.Length;
            if (total > MaxPivotFields)
                throw new ArgumentException("pivot.create allows at most " + MaxPivotFields + " fields in total.");
            var axis = new HashSet<string>(rows.Concat(cols).Concat(filters), StringComparer.OrdinalIgnoreCase);
            if (axis.Count != rows.Length + cols.Length + filters.Length)
                throw new ArgumentException("A field cannot appear in more than one of rowFields, columnFields and filterFields.");

            string style = CapabilityArgs.S(a, "style", "PivotStyleMedium9").Trim();
            if (style.Length > 0 && !IsPivotStyle(style))
                throw new ArgumentException("style must be a built-in pivot style such as PivotStyleMedium9 (or empty for none).");

            return new PivotSpec
            {
                Name = name, RowFields = rows, ColumnFields = cols, FilterFields = filters,
                ValueFields = values, Style = style
            };
        }

        public static bool IsPivotStyle(string style)
        {
            if (string.IsNullOrEmpty(style)) return false;
            foreach (var prefix in new[] { "PivotStyleLight", "PivotStyleMedium", "PivotStyleDark" })
            {
                if (style.StartsWith(prefix, StringComparison.Ordinal))
                {
                    string suffix = style.Substring(prefix.Length);
                    int n;
                    return suffix.Length > 0 && int.TryParse(suffix, out n) && n >= 1 && n <= 28;
                }
            }
            return false;
        }

        public static string ValidateAltText(JObject a)
        {
            string alt = CapabilityArgs.S(a, "altText", "").Trim();
            if (alt.Length > 1000) throw new ArgumentException("altText must be at most 1000 characters.");
            return alt;
        }

        public static string ValidateShapeName(string name, bool required)
        {
            string n = (name ?? "").Trim();
            if (required && n.Length == 0) throw new ArgumentException("name is required.");
            if (n.Length > 255) throw new ArgumentException("name must be at most 255 characters.");
            if (n.Any(char.IsControl)) throw new ArgumentException("name contains control characters.");
            return n;
        }
    }

    /// <summary>
    /// Media/analysis capabilities added after the coverage audit (docs/CAPABILITY-COVERAGE.md):
    /// picture insertion in all three hosts, Excel pivot tables/sparklines/paper setup, Word and
    /// PowerPoint native charts, Word styles, PowerPoint sections/transitions. Reachable only via
    /// execute_office_capability, so preview/confirmation and document-scope checks still apply;
    /// <see cref="DescribePreview"/> additionally validates arguments before confirmation so the
    /// user approves a concrete, already-checked operation. Every creation verifies its result
    /// by reading it back and removes its own partial object on failure.
    /// </summary>
    public static class OfficeCapabilityMedia
    {
        public static IEnumerable<OfficeCapabilityDescriptor> Descriptors()
        {
            var x = new List<OfficeCapabilityDescriptor>();
            Add(x, HostType.Excel, "picture.insert", "Pictures",
                "Insert a local picture file anchored at a cell, with optional size, name and alt text.",
                "sheet,address,path,width(optional,points),height(optional,points),name(optional),altText(optional)");
            Add(x, HostType.Excel, "shape.delete", "Shapes",
                "Delete a worksheet shape or picture by name.", "sheet,shape");
            Add(x, HostType.Excel, "pivot.create", "PivotTable",
                "Create a pivot table from a range or named table with row/column/filter/value fields.",
                "sheet,address|table,destinationSheet(optional),destinationAddress,name,rowFields[],columnFields[],filterFields[],valueFields[{field,function=sum|count|average|max|min|product}],style(optional, default PivotStyleMedium9),grandTotals(optional, default true)");
            Add(x, HostType.Excel, "pivot.refresh", "PivotTable",
                "Refresh an existing pivot table from its source data.", "sheet,name");
            Add(x, HostType.Excel, "sparkline.add", "Sparklines",
                "Add line/column/win-loss sparklines for a source range into a destination column or row.",
                "sheet,address,sourceAddress,sourceSheet(optional, default the destination sheet),type=line|column|winLoss (default line)");
            Add(x, HostType.Excel, "page.paper", "Page Layout",
                "Set paper size and optionally print gridlines/headings.",
                "sheet,paper=a4|a3|a5|letter|legal|tabloid (default a4),printGridlines(optional, unchanged when omitted),printHeadings(optional, unchanged when omitted)");

            Add(x, HostType.Word, "picture.insert", "Pictures",
                "Insert a local picture file inline at the current selection, with optional size and alt text.",
                "path,width(optional,points),height(optional,points),altText(optional)");
            Add(x, HostType.Word, "chart.insert", "Charts",
                "Insert a native Word chart with embedded data at the current selection.",
                "type=column|bar|line|pie|area (default column),title(optional),categories[],series[{name,values[]}],width(optional,points),height(optional,points)");
            Add(x, HostType.Word, "style.create", "Styles",
                "Create a new paragraph style (refuses to overwrite an existing style).",
                "name,fontName(optional),fontSize(optional),bold(optional),color(optional #RRGGBB),spaceAfter(optional,points)");
            Add(x, HostType.Word, "table.style", "Tables",
                "Apply a named table style to the table containing the selection.", "style");

            Add(x, HostType.PowerPoint, "picture.insert", "Pictures",
                "Insert a local picture file on a slide, with optional position, size, name and alt text.",
                "slide,path,left(optional, default 50),top(optional, default 50),width(optional,points),height(optional,points),name(optional),altText(optional)");
            Add(x, HostType.PowerPoint, "chart.insert", "Charts",
                "Insert a native PowerPoint chart with embedded data on a slide.",
                "slide,type=column|bar|line|pie|area (default column),title(optional),categories[],series[{name,values[]}],left(optional, default 50),top(optional, default 50),width(optional, default 600),height(optional, default 350)");
            Add(x, HostType.PowerPoint, "section.add", "Sections",
                "Add a named section starting at a slide.", "slide,name");
            Add(x, HostType.PowerPoint, "transition.set", "Transitions",
                "Set a slide transition type and duration.",
                "slide,type=none|fade|push|wipe|split|blinds|checkerboard|cover|dissolve (default fade),seconds(optional, duration unchanged when omitted)");
            return x;
        }

        private static void Add(List<OfficeCapabilityDescriptor> list, HostType host, string id,
            string category, string description, string args)
        {
            list.Add(new OfficeCapabilityDescriptor
            { Host = host, Id = id, Category = category, Description = description, Arguments = args });
        }

        /// <summary>
        /// Pre-confirmation validation + human-readable preview detail for the new capabilities.
        /// Returns null for capabilities owned elsewhere. Throws ArgumentException with a precise
        /// message when arguments are invalid, so bad input is rejected before the user is asked
        /// to confirm anything.
        /// </summary>
        public static string DescribePreview(HostType host, string id, JObject a)
        {
            switch (id)
            {
                case "picture.insert":
                {
                    string path = OfficeCapabilityInputValidation.ValidatePicturePath(CapabilityArgs.S(a, "path", ""));
                    var file = new FileInfo(path);
                    OfficeCapabilityInputValidation.ValidatePictureFile(path, file.Exists, file.Exists ? file.Length : 0);
                    OfficeCapabilityInputValidation.ValidateAltText(a);
                    return "Insert picture " + Path.GetFileName(path) + " (" + file.Length + " bytes) from " + path +
                           " into the active " + host + " document. The file is embedded, not linked.";
                }
                case "pivot.create":
                {
                    var spec = OfficeCapabilityInputValidation.ValidatePivot(a);
                    return "Create pivot table '" + spec.Name + "' rows=[" + string.Join(", ", spec.RowFields) +
                           "] columns=[" + string.Join(", ", spec.ColumnFields) + "] values=[" +
                           string.Join(", ", spec.ValueFields.Select(v => v.Function + " of " + v.Field)) +
                           "] at " + CapabilityArgs.S(a, "destinationSheet", CapabilityArgs.S(a, "sheet", "active sheet")) +
                           "!" + CapabilityArgs.S(a, "destinationAddress", "?") + ".";
                }
                case "chart.insert":
                {
                    var spec = OfficeCapabilityInputValidation.ValidateChart(a);
                    return "Insert a native " + spec.Type + " chart" +
                           (spec.Title.Length > 0 ? " '" + spec.Title + "'" : "") + " with " +
                           spec.Series.Length + " series over " + spec.Categories.Length +
                           " categories. Embedded chart data is written in a brief visible Excel window.";
                }
                case "section.add":
                {
                    string name = PowerPointFidelity.ValidateBoundedName(
                        CapabilityArgs.S(a, "name", ""), "name", 255);
                    int slide = CapabilityArgs.I(a, "slide", 1, 1, 10000);
                    return "Add section '" + name + "' starting at slide " +
                        slide + ".";
                }
                case "transition.set":
                {
                    string type = PowerPointFidelity.ValidateTransitionType(
                        CapabilityArgs.S(a, "type", "fade"));
                    int slide = CapabilityArgs.I(a, "slide", 1, 1, 10000);
                    if (CapabilityArgs.Has(a, "seconds"))
                        CapabilityArgs.D(a, "seconds", 1, 0, 60);
                    return "Set slide " + slide + " transition to " + type +
                        ".";
                }
                case "sparkline.add":
                case "page.paper":
                case "pivot.refresh":
                case "shape.delete":
                case "style.create":
                case "table.style":
                    return "Execute " + id + " with validated Office Object Model arguments.";
                default:
                    return null;
            }
        }

        private static void Release(object com)
        {
            if (com == null) return;
            try { if (Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com); } catch { }
        }

        private static string ExistingPicture(JObject a)
        {
            string path = OfficeCapabilityInputValidation.ValidatePicturePath(CapabilityArgs.S(a, "path", ""));
            var file = new FileInfo(path);
            OfficeCapabilityInputValidation.ValidatePictureFile(path, file.Exists, file.Length);
            return path;
        }

        // ------------------------------------------------------------------ Excel
        public static bool TryApplyExcel(Excel.Application app, string id, JObject a)
        {
            var wb = app.ActiveWorkbook;
            if (wb == null) throw new InvalidOperationException("No active workbook.");
            Func<Excel.Worksheet> sheet = () =>
            {
                string n = CapabilityArgs.S(a, "sheet", "").Trim();
                var ws = string.IsNullOrWhiteSpace(n) ? app.ActiveSheet as Excel.Worksheet
                                                       : wb.Worksheets[n] as Excel.Worksheet;
                if (ws == null) throw new InvalidOperationException("Worksheet not found.");
                return ws;
            };

            switch (id)
            {
                case "picture.insert": InsertExcelPicture(sheet, a); return true;
                case "shape.delete":
                {
                    var ws = sheet();
                    string name = OfficeCapabilityInputValidation.ValidateShapeName(CapabilityArgs.S(a, "shape", ""), true);
                    int before = ws.Shapes.Count;
                    Excel.Shape shape = null;
                    try
                    {
                        shape = ws.Shapes.Item(name);
                        shape.Delete();
                    }
                    catch (COMException) { throw new InvalidOperationException("Shape not found on this sheet: " + name); }
                    finally { Release(shape); }
                    if (ws.Shapes.Count != before - 1)
                        throw new InvalidOperationException("Shape delete read-back verification failed for '" + name + "'.");
                    return true;
                }
                case "pivot.create": CreatePivot(app, wb, sheet, a); return true;
                case "pivot.refresh":
                {
                    var ws = sheet();
                    string name = OfficeCapabilityInputValidation.ValidateShapeName(CapabilityArgs.S(a, "name", ""), true);
                    Excel.PivotTable pt = null;
                    try
                    {
                        pt = ws.PivotTables(name) as Excel.PivotTable;
                        if (pt == null) throw new InvalidOperationException("Pivot table not found: " + name);
                        if (!pt.RefreshTable())
                            throw new InvalidOperationException("Pivot table '" + name + "' could not be refreshed (source unavailable?).");
                    }
                    catch (COMException) { throw new InvalidOperationException("Pivot table not found: " + name); }
                    finally { Release(pt); }
                    return true;
                }
                case "sparkline.add": AddSparkline(wb, sheet, a); return true;
                case "page.paper":
                {
                    var ws = sheet();
                    string paper = CapabilityArgs.S(a, "paper", "a4").Trim().ToLowerInvariant();
                    Excel.XlPaperSize size;
                    switch (paper)
                    {
                        case "a4": size = Excel.XlPaperSize.xlPaperA4; break;
                        case "a3": size = Excel.XlPaperSize.xlPaperA3; break;
                        case "a5": size = Excel.XlPaperSize.xlPaperA5; break;
                        case "letter": size = Excel.XlPaperSize.xlPaperLetter; break;
                        case "legal": size = Excel.XlPaperSize.xlPaperLegal; break;
                        case "tabloid": size = Excel.XlPaperSize.xlPaperTabloid; break;
                        default: throw new ArgumentException("paper must be a4, a3, a5, letter, legal or tabloid.");
                    }
                    var setup = ws.PageSetup;
                    var specs = new List<PageSetupSpec>
                    {
                        new PageSetupSpec("PaperSize",
                            PageSetupValue.Enum, size,
                            () => setup.PaperSize,
                            v => setup.PaperSize =
                                (Excel.XlPaperSize)v)
                    };
                    if (CapabilityArgs.Has(a, "printGridlines"))
                        specs.Add(new PageSetupSpec("PrintGridlines",
                            PageSetupValue.Bool,
                            CapabilityArgs.B(a, "printGridlines"),
                            () => setup.PrintGridlines,
                            v => setup.PrintGridlines =
                                Convert.ToBoolean(v)));
                    if (CapabilityArgs.Has(a, "printHeadings"))
                        specs.Add(new PageSetupSpec("PrintHeadings",
                            PageSetupValue.Bool,
                            CapabilityArgs.B(a, "printHeadings"),
                            () => setup.PrintHeadings,
                            v => setup.PrintHeadings =
                                Convert.ToBoolean(v)));
                    PageSetupGuard.Execute("execute_office_capability",
                        "page_setup", ws.Name, "unknown", id, true, specs);
                    return true;
                }
                default: return false;
            }
        }

        private static void InsertExcelPicture(Func<Excel.Worksheet> sheet, JObject a)
        {
            string path = ExistingPicture(a);
            string alt = OfficeCapabilityInputValidation.ValidateAltText(a);
            string name = OfficeCapabilityInputValidation.ValidateShapeName(CapabilityArgs.S(a, "name", ""), false);
            string address = CapabilityArgs.RangeAddress(a);
            var ws = sheet();
            if (name.Length > 0)
                foreach (Excel.Shape existing in ws.Shapes)
                    if (string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A shape named '" + name + "' already exists on this sheet.");

            Excel.Range anchor = null;
            Excel.Shape shape = null;
            int before = ws.Shapes.Count;
            try
            {
                anchor = ws.Range[address];
                if (anchor.Areas.Count != 1 || Convert.ToInt64(anchor.Cells.CountLarge) != 1)
                    throw new ArgumentException("address must be a single anchor cell.");
                double left = CapabilityArgs.Has(a, "left") ? CapabilityArgs.D(a, "left", 0, 0, 10000) : Convert.ToDouble(anchor.Left);
                double top = CapabilityArgs.Has(a, "top") ? CapabilityArgs.D(a, "top", 0, 0, 10000) : Convert.ToDouble(anchor.Top);
                // -1 keeps the picture's native size on that axis; resize afterwards so a
                // single supplied dimension preserves the aspect ratio.
                shape = ws.Shapes.AddPicture(path, Office.MsoTriState.msoFalse, Office.MsoTriState.msoTrue,
                    (float)left, (float)top, -1f, -1f);
                shape.LockAspectRatio = Office.MsoTriState.msoTrue;
                if (CapabilityArgs.Has(a, "width")) shape.Width = (float)CapabilityArgs.D(a, "width", shape.Width, 1, 3000);
                if (CapabilityArgs.Has(a, "height")) shape.Height = (float)CapabilityArgs.D(a, "height", shape.Height, 1, 3000);
                shape.Placement = Excel.XlPlacement.xlMoveAndSize;
                if (name.Length > 0) shape.Name = name;
                if (alt.Length > 0) shape.AlternativeText = alt;
                try { shape.Select(); } catch { /* sheet may not be active; picture is inserted */ }
                if (ws.Shapes.Count != before + 1 || shape.Type != Office.MsoShapeType.msoPicture)
                    throw new InvalidOperationException("Picture insert read-back verification failed.");
            }
            catch
            {
                if (shape != null) { try { shape.Delete(); } catch { } }
                throw;
            }
            finally { Release(anchor); Release(shape); }
        }

        private static void CreatePivot(Excel.Application app, Excel.Workbook wb,
            Func<Excel.Worksheet> sheet, JObject a)
        {
            var spec = OfficeCapabilityInputValidation.ValidatePivot(a);
            var ws = sheet();
            string tableName = CapabilityArgs.S(a, "table", "").Trim();
            string address = CapabilityArgs.S(a, "address", "").Trim();
            if ((tableName.Length == 0) == (address.Length == 0))
                throw new ArgumentException("Provide exactly one source: address (range) or table (named table).");
            string destAddress = CapabilityArgs.S(a, "destinationAddress", "").Trim();
            if (destAddress.Length == 0)
                throw new ArgumentException("destinationAddress is required (the empty top-left cell for the pivot table).");
            string destSheetName = CapabilityArgs.S(a, "destinationSheet", "").Trim();
            var destSheet = destSheetName.Length == 0 ? ws : wb.Worksheets[destSheetName] as Excel.Worksheet;
            if (destSheet == null) throw new InvalidOperationException("Destination worksheet not found: " + destSheetName);

            Excel.Range source = null, destination = null;
            Excel.PivotCache cache = null;
            Excel.PivotTable pivot = null;
            try
            {
                if (tableName.Length > 0)
                {
                    Excel.ListObject table = null;
                    try { table = ws.ListObjects[tableName]; source = table.Range; }
                    catch (COMException) { throw new InvalidOperationException("Table not found on this sheet: " + tableName); }
                    finally { Release(table); }
                }
                else
                {
                    if (!HostGuards.IsUnqualifiedRangeAddress(address))
                        throw new ArgumentException("address must be an unqualified A1-style address.");
                    source = ws.Range[address];
                }
                if (source.Areas.Count != 1)
                    throw new ArgumentException("Pivot source must be one contiguous range.");
                long cells = Convert.ToInt64(source.Cells.CountLarge);
                if (cells > 200000)
                    throw new ArgumentException("Pivot source exceeds the 200,000-cell capability limit.");
                if (source.Rows.Count < 2 || source.Columns.Count < 1)
                    throw new ArgumentException("Pivot source needs a header row plus at least one data row.");

                // Header names are the field names; require them present and unique so field
                // references below are unambiguous.
                var headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 1; c <= source.Columns.Count; c++)
                {
                    var cell = (Excel.Range)source.Cells[1, c];
                    string header = Convert.ToString(cell.Value2);
                    Release(cell);
                    if (string.IsNullOrWhiteSpace(header))
                        throw new ArgumentException("Pivot source header row has an empty cell in column " + c + ".");
                    if (!headers.Add(header.Trim()))
                        throw new ArgumentException("Pivot source has a duplicate header: " + header.Trim());
                }
                foreach (string field in spec.RowFields.Concat(spec.ColumnFields).Concat(spec.FilterFields)
                             .Concat(spec.ValueFields.Select(v => v.Field)))
                    if (!headers.Contains(field))
                        throw new ArgumentException("Field '" + field + "' is not a header in the pivot source. Headers: " +
                                                    string.Join(", ", headers.OrderBy(h => h)));

                if (!HostGuards.IsUnqualifiedRangeAddress(destAddress))
                    throw new ArgumentException("destinationAddress must be an unqualified A1-style address.");
                destination = destSheet.Range[destAddress];
                if (Convert.ToInt64(destination.Cells.CountLarge) != 1)
                    throw new ArgumentException("destinationAddress must be a single cell.");
                if (destination.Value2 != null)
                    throw new InvalidOperationException("Destination cell " + destAddress + " is not empty; choose an empty area so nothing is overwritten.");
                if (string.Equals(destSheet.Name, ws.Name, StringComparison.OrdinalIgnoreCase)
                    && destination.Row >= source.Row && destination.Row < source.Row + source.Rows.Count
                    && destination.Column >= source.Column && destination.Column < source.Column + source.Columns.Count)
                    throw new InvalidOperationException("Destination cell is inside the pivot source range; choose an empty area outside the source data.");
                // PivotTable names are workbook-unique, not per-sheet.
                foreach (Excel.Worksheet anySheet in wb.Worksheets)
                    foreach (Excel.PivotTable existing in (Excel.PivotTables)anySheet.PivotTables())
                        if (string.Equals(existing.Name, spec.Name, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("A pivot table named '" + spec.Name + "' already exists in this workbook.");

                cache = wb.PivotCaches().Create(Excel.XlPivotTableSourceType.xlDatabase, source);
                pivot = cache.CreatePivotTable(destination, spec.Name);
                pivot.ManualUpdate = true;
                try
                {
                    ApplyPivotFields(pivot, spec.RowFields, Excel.XlPivotFieldOrientation.xlRowField);
                    ApplyPivotFields(pivot, spec.ColumnFields, Excel.XlPivotFieldOrientation.xlColumnField);
                    ApplyPivotFields(pivot, spec.FilterFields, Excel.XlPivotFieldOrientation.xlPageField);
                    foreach (var value in spec.ValueFields)
                    {
                        Excel.PivotField field = null;
                        try
                        {
                            field = pivot.PivotFields(value.Field) as Excel.PivotField;
                            string caption = CaptionFor(value);
                            int suffix = 2;
                            string unique = caption;
                            while (DataFieldCaptionExists(pivot, unique)) unique = caption + " (" + suffix++ + ")";
                            pivot.AddDataField(field, unique, Consolidation(value.Function));
                        }
                        finally { Release(field); }
                    }
                    if (spec.Style.Length > 0) pivot.TableStyle2 = spec.Style;
                    bool grandTotals = CapabilityArgs.B(a, "grandTotals", true);
                    pivot.RowGrand = grandTotals;
                    pivot.ColumnGrand = grandTotals;
                }
                finally { pivot.ManualUpdate = false; }
                pivot.RefreshTable();
                destSheet.Activate();
                var range = pivot.TableRange1;
                if (range == null) throw new InvalidOperationException("Pivot table read-back verification failed (no result range).");
                Release(range);
                if (!string.Equals(pivot.Name, spec.Name, StringComparison.OrdinalIgnoreCase)
                    || ((Excel.PivotFields)pivot.DataFields[Type.Missing]).Count != spec.ValueFields.Length)
                    throw new InvalidOperationException("Pivot table read-back verification failed.");
            }
            catch (Exception ex)
            {
                if (pivot != null)
                {
                    // Best-effort removal of only the pivot this call created.
                    try { var r = pivot.TableRange2; r.Clear(); Release(r); } catch { }
                }
                if (ex is ArgumentException || ex is InvalidOperationException) throw;
                throw new InvalidOperationException("pivot.create failed: " + ex.Message, ex);
            }
            finally
            {
                Release(pivot); Release(cache); Release(destination); Release(source);
            }
        }

        private static void ApplyPivotFields(Excel.PivotTable pivot, string[] fields,
            Excel.XlPivotFieldOrientation orientation)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                Excel.PivotField field = null;
                try
                {
                    field = pivot.PivotFields(fields[i]) as Excel.PivotField;
                    field.Orientation = orientation;
                    field.Position = i + 1;
                }
                finally { Release(field); }
            }
        }

        private static bool DataFieldCaptionExists(Excel.PivotTable pivot, string caption)
        {
            foreach (Excel.PivotField field in (Excel.PivotFields)pivot.DataFields[Type.Missing])
                if (string.Equals(field.Name, caption, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string CaptionFor(OfficeCapabilityInputValidation.PivotValueSpec value)
        {
            string prefix = value.Function == "count" ? "Count of "
                : value.Function == "average" ? "Average of "
                : value.Function == "max" ? "Max of "
                : value.Function == "min" ? "Min of "
                : value.Function == "product" ? "Product of " : "Sum of ";
            return prefix + value.Field;
        }

        private static Excel.XlConsolidationFunction Consolidation(string function)
        {
            switch (function)
            {
                case "count": return Excel.XlConsolidationFunction.xlCount;
                case "average": return Excel.XlConsolidationFunction.xlAverage;
                case "max": return Excel.XlConsolidationFunction.xlMax;
                case "min": return Excel.XlConsolidationFunction.xlMin;
                case "product": return Excel.XlConsolidationFunction.xlProduct;
                default: return Excel.XlConsolidationFunction.xlSum;
            }
        }

        private static void AddSparkline(Excel.Workbook wb, Func<Excel.Worksheet> sheet, JObject a)
        {
            var ws = sheet();
            string address = CapabilityArgs.RangeAddress(a);
            string sourceAddress = CapabilityArgs.RangeAddress(a, "sourceAddress");
            string type = CapabilityArgs.S(a, "type", "line").Trim().ToLowerInvariant();
            Excel.XlSparkType sparkType;
            if (type == "line") sparkType = Excel.XlSparkType.xlSparkLine;
            else if (type == "column") sparkType = Excel.XlSparkType.xlSparkColumn;
            else if (type == "winloss") sparkType = Excel.XlSparkType.xlSparkColumnStacked100;
            else throw new ArgumentException("type must be line, column or winLoss.");
            string sourceSheetName = CapabilityArgs.S(a, "sourceSheet", "").Trim();
            var sourceSheet = sourceSheetName.Length == 0 ? ws : wb.Worksheets[sourceSheetName] as Excel.Worksheet;
            if (sourceSheet == null) throw new InvalidOperationException("Source worksheet not found: " + sourceSheetName);

            Excel.Range destination = null, source = null;
            Excel.SparklineGroup group = null;
            try
            {
                destination = ws.Range[address];
                source = sourceSheet.Range[sourceAddress];
                if (destination.Areas.Count != 1 || source.Areas.Count != 1)
                    throw new ArgumentException("Sparkline source and destination must each be one contiguous range.");
                if (Convert.ToInt64(source.Cells.CountLarge) > 100000)
                    throw new ArgumentException("Sparkline source exceeds the 100,000-cell capability limit.");
                long destCells = Convert.ToInt64(destination.Cells.CountLarge);
                if (destCells < 1 || destCells > 1000)
                    throw new ArgumentException("Sparkline destination must be 1..1000 cells.");
                bool vertical = destination.Columns.Count == 1 && destCells == source.Rows.Count;
                bool horizontal = destination.Rows.Count == 1 && destCells == source.Columns.Count;
                if (!vertical && !horizontal)
                    throw new ArgumentException("Sparkline destination must be a single column with one cell per source row, or a single row with one cell per source column.");
                int before = destination.SparklineGroups.Count;
                // External address: a bare $A$1:$E$10 would resolve on the
                // destination sheet when sourceSheet differs.
                group = destination.SparklineGroups.Add(sparkType,
                    source.Address[true, true, Excel.XlReferenceStyle.xlA1, true]);
                if (group == null || destination.SparklineGroups.Count < before + 1)
                    throw new InvalidOperationException("Sparkline read-back verification failed.");
            }
            finally { Release(group); Release(source); Release(destination); }
        }

        // ------------------------------------------------------------------ Word
        public static bool TryApplyWord(Word.Application app, string id, JObject a)
        {
            var doc = CapabilityArgs.ActiveWordDocument(app);
            if (doc == null) throw new InvalidOperationException("No active Word document.");
            var sel = app.Selection;
            switch (id)
            {
                case "picture.insert":
                {
                    string path = ExistingPicture(a);
                    string alt = OfficeCapabilityInputValidation.ValidateAltText(a);
                    int before = doc.InlineShapes.Count;
                    Word.InlineShape shape = null;
                    try
                    {
                        shape = doc.InlineShapes.AddPicture(path, false, true, sel.Range);
                        shape.LockAspectRatio = Office.MsoTriState.msoTrue;
                        if (CapabilityArgs.Has(a, "width")) shape.Width = (float)CapabilityArgs.D(a, "width", shape.Width, 1, 2000);
                        if (CapabilityArgs.Has(a, "height")) shape.Height = (float)CapabilityArgs.D(a, "height", shape.Height, 1, 2000);
                        if (alt.Length > 0) shape.AlternativeText = alt;
                        if (doc.InlineShapes.Count != before + 1
                            || shape.Type != Word.WdInlineShapeType.wdInlineShapePicture)
                            throw new InvalidOperationException("Picture insert read-back verification failed.");
                    }
                    catch
                    {
                        if (shape != null) { try { shape.Delete(); } catch { } }
                        throw;
                    }
                    finally { Release(shape); }
                    return true;
                }
                case "chart.insert":
                {
                    var spec = OfficeCapabilityInputValidation.ValidateChart(a);
                    int before = doc.InlineShapes.Count;
                    Word.InlineShape shape = null;
                    try
                    {
                        shape = doc.InlineShapes.AddChart2(-1, OfficeChartType(spec.Type), sel.Range);
                        if (CapabilityArgs.Has(a, "width")) shape.Width = (float)CapabilityArgs.D(a, "width", shape.Width, 50, 2000);
                        if (CapabilityArgs.Has(a, "height")) shape.Height = (float)CapabilityArgs.D(a, "height", shape.Height, 50, 2000);
                        FillChartData(shape.Chart, spec);
                        if (doc.InlineShapes.Count != before + 1
                            || shape.Type != Word.WdInlineShapeType.wdInlineShapeChart
                            || shape.HasChart != Office.MsoTriState.msoTrue)
                            throw new InvalidOperationException("Chart insert read-back verification failed.");
                    }
                    catch (Exception ex)
                    {
                        if (shape != null) { try { shape.Delete(); } catch { } }
                        if (ex is ArgumentException || ex is InvalidOperationException) throw;
                        throw new InvalidOperationException("chart.insert failed: " + ex.Message, ex);
                    }
                    finally { Release(shape); }
                    return true;
                }
                case "style.create":
                {
                    string name = OfficeCapabilityInputValidation.ValidateShapeName(CapabilityArgs.S(a, "name", ""), true);
                    foreach (Word.Style existing in doc.Styles)
                        if (string.Equals(existing.NameLocal, name, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("A style named '" + name + "' already exists; refusing to overwrite it.");
                    // Validate everything before creating the style, so a bad
                    // argument cannot leave an orphan style behind.
                    string colorCheck = CapabilityArgs.S(a, "color", "");
                    if (colorCheck.Length > 0) CapabilityArgs.ColorOle(colorCheck);
                    if (CapabilityArgs.Has(a, "fontSize")) CapabilityArgs.D(a, "fontSize", 11, 6, 96);
                    if (CapabilityArgs.Has(a, "bold")) CapabilityArgs.B(a, "bold");
                    if (CapabilityArgs.Has(a, "spaceAfter")) CapabilityArgs.D(a, "spaceAfter", 6, 0, 500);
                    Word.Style style = null;
                    try
                    {
                        style = doc.Styles.Add(name, Word.WdStyleType.wdStyleTypeParagraph);
                        string fontName = CapabilityArgs.S(a, "fontName", "").Trim();
                        if (fontName.Length > 0) { style.Font.Name = fontName; style.Font.NameBi = fontName; }
                        if (CapabilityArgs.Has(a, "fontSize")) { style.Font.Size = (float)CapabilityArgs.D(a, "fontSize", 11, 6, 96); style.Font.SizeBi = style.Font.Size; }
                        if (CapabilityArgs.Has(a, "bold")) { style.Font.Bold = CapabilityArgs.B(a, "bold") ? -1 : 0; style.Font.BoldBi = style.Font.Bold; }
                        string color = CapabilityArgs.S(a, "color", "");
                        if (color.Length > 0) style.Font.Color = (Word.WdColor)CapabilityArgs.ColorOle(color);
                        if (CapabilityArgs.Has(a, "spaceAfter"))
                            style.ParagraphFormat.SpaceAfter = (float)CapabilityArgs.D(a, "spaceAfter", 6, 0, 500);
                        if (!doc.Styles.Cast<Word.Style>().Any(s =>
                                string.Equals(s.NameLocal, name, StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException("Style create read-back verification failed.");
                    }
                    finally { Release(style); }
                    return true;
                }
                case "table.style":
                {
                    if (sel.Tables.Count < 1) throw new InvalidOperationException("Selection is not inside a table.");
                    string styleName = OfficeCapabilityInputValidation.ValidateShapeName(CapabilityArgs.S(a, "style", ""), true);
                    var table = sel.Tables[1];
                    try
                    {
                        table.set_Style(styleName);
                        var applied = table.get_Style() as Word.Style;
                        string appliedName = applied == null ? "" : applied.NameLocal;
                        Release(applied);
                        // NameLocal is localized: a built-in style applied by its
                        // English name reads back in the UI language, so only a
                        // missing style is a verification failure.
                        if (appliedName.Length == 0)
                            throw new InvalidOperationException("Table style read-back verification failed.");
                    }
                    catch (COMException)
                    {
                        throw new ArgumentException("Unknown Word table style: " + styleName);
                    }
                    finally { Release(table); }
                    return true;
                }
                default: return false;
            }
        }

        // ------------------------------------------------------------------ PowerPoint
        public static bool TryApplyPowerPoint(Ppt.Application app, string id, JObject a)
        {
            var pres = CapabilityArgs.ActivePresentation(app);
            if (pres == null) throw new InvalidOperationException("No active presentation.");
            Func<Ppt.Slide> slide = () => pres.Slides[CapabilityArgs.I(a, "slide", 1, 1, pres.Slides.Count)];
            switch (id)
            {
                case "picture.insert":
                {
                    string path = ExistingPicture(a);
                    string alt = OfficeCapabilityInputValidation.ValidateAltText(a);
                    string name = OfficeCapabilityInputValidation.ValidateShapeName(CapabilityArgs.S(a, "name", ""), false);
                    var target = slide();
                    if (name.Length > 0)
                        foreach (Ppt.Shape existing in target.Shapes)
                            if (string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("A shape named '" + name + "' already exists on this slide.");
                    int before = target.Shapes.Count;
                    Ppt.Shape shape = null;
                    try
                    {
                        float left = (float)CapabilityArgs.D(a, "left", 50, -1000, 5000);
                        float top = (float)CapabilityArgs.D(a, "top", 50, -1000, 5000);
                        shape = target.Shapes.AddPicture(path, Office.MsoTriState.msoFalse,
                            Office.MsoTriState.msoTrue, left, top, -1f, -1f);
                        shape.LockAspectRatio = Office.MsoTriState.msoTrue;
                        if (CapabilityArgs.Has(a, "width")) shape.Width = (float)CapabilityArgs.D(a, "width", shape.Width, 1, 3000);
                        if (CapabilityArgs.Has(a, "height")) shape.Height = (float)CapabilityArgs.D(a, "height", shape.Height, 1, 3000);
                        if (name.Length > 0) shape.Name = name;
                        if (alt.Length > 0) shape.AlternativeText = alt;
                        try { shape.Select(); } catch { /* slide may not be active; picture is inserted */ }
                        if (target.Shapes.Count != before + 1
                            || shape.Type != Office.MsoShapeType.msoPicture)
                            throw new InvalidOperationException("Picture insert read-back verification failed.");
                    }
                    catch
                    {
                        if (shape != null) { try { shape.Delete(); } catch { } }
                        throw;
                    }
                    finally { Release(shape); }
                    return true;
                }
                case "chart.insert":
                {
                    var spec = OfficeCapabilityInputValidation.ValidateChart(a);
                    var target = slide();
                    int before = target.Shapes.Count;
                    Ppt.Shape shape = null;
                    try
                    {
                        float left = (float)CapabilityArgs.D(a, "left", 50, -1000, 5000);
                        float top = (float)CapabilityArgs.D(a, "top", 50, -1000, 5000);
                        float width = (float)CapabilityArgs.D(a, "width", 600, 50, 3000);
                        float height = (float)CapabilityArgs.D(a, "height", 350, 50, 3000);
                        shape = target.Shapes.AddChart2(-1, OfficeChartType(spec.Type), left, top, width, height,
                            false);
                        FillChartData(shape.Chart, spec);
                        try { shape.Select(); } catch { /* slide may not be active; chart is inserted */ }
                        if (target.Shapes.Count != before + 1
                            || shape.HasChart != Office.MsoTriState.msoTrue)
                            throw new InvalidOperationException("Chart insert read-back verification failed.");
                    }
                    catch (Exception ex)
                    {
                        if (shape != null) { try { shape.Delete(); } catch { } }
                        if (ex is ArgumentException || ex is InvalidOperationException) throw;
                        throw new InvalidOperationException("chart.insert failed: " + ex.Message, ex);
                    }
                    finally { Release(shape); }
                    return true;
                }
                case "section.add":
                {
                    string name = PowerPointFidelity.ValidateBoundedName(
                        CapabilityArgs.S(a, "name", ""), "name", 255);
                    int slideIndex = CapabilityArgs.I(a, "slide", 1, 1, pres.Slides.Count);
                    int before = pres.SectionProperties.Count;
                    int sectionIndex = pres.SectionProperties.AddSection(slideIndex, name);
                    if (pres.SectionProperties.Count != before + 1
                        || !string.Equals(pres.SectionProperties.Name(sectionIndex), name, StringComparison.Ordinal))
                    {
                        // Remove the half-added section header
                        // (slides stay) instead of leaving it behind.
                        try
                        {
                            pres.SectionProperties.GetType().InvokeMember(
                                "Delete",
                                System.Reflection.BindingFlags.InvokeMethod,
                                null, pres.SectionProperties,
                                new object[] { sectionIndex, false });
                        }
                        catch { }
                        throw new InvalidOperationException("Section add read-back verification failed.");
                    }
                    return true;
                }
                case "transition.set":
                {
                    var target = slide();
                    string type = CapabilityArgs.S(a, "type", "fade").Trim().ToLowerInvariant();
                    Ppt.PpEntryEffect effect;
                    switch (type)
                    {
                        case "none": effect = Ppt.PpEntryEffect.ppEffectNone; break;
                        case "fade": effect = Ppt.PpEntryEffect.ppEffectFadeSmoothly; break;
                        case "push": effect = Ppt.PpEntryEffect.ppEffectPushLeft; break;
                        case "wipe": effect = Ppt.PpEntryEffect.ppEffectWipeRight; break;
                        case "split": effect = Ppt.PpEntryEffect.ppEffectSplitHorizontalOut; break;
                        case "blinds": effect = Ppt.PpEntryEffect.ppEffectBlindsHorizontal; break;
                        case "checkerboard": effect = Ppt.PpEntryEffect.ppEffectCheckerboardAcross; break;
                        case "cover": effect = Ppt.PpEntryEffect.ppEffectCoverLeft; break;
                        case "dissolve": effect = Ppt.PpEntryEffect.ppEffectDissolve; break;
                        default:
                            throw new ArgumentException("type must be none, fade, push, wipe, split, blinds, checkerboard, cover or dissolve.");
                    }
                    float? duration = CapabilityArgs.Has(a, "seconds")
                        ? (float?)CapabilityArgs.D(a, "seconds", 1, 0, 60)
                        : null;
                    if (duration.HasValue && duration.Value <= 0)
                        throw new ArgumentException(
                            "seconds must be greater than 0 (a zero-duration transition is no transition).");
                    var transition = target.SlideShowTransition;
                    var oldEffect = transition.EntryEffect;
                    float oldDuration = transition.Duration;
                    try
                    {
                        transition.EntryEffect = effect;
                        if (duration.HasValue)
                            transition.Duration = duration.Value;
                        if (transition.EntryEffect != effect ||
                            (duration.HasValue &&
                             Math.Abs(transition.Duration - duration.Value) > 0.05))
                            throw new InvalidOperationException("Transition read-back verification failed.");
                    }
                    catch
                    {
                        try
                        {
                            transition.EntryEffect = oldEffect;
                            transition.Duration = oldDuration;
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                default: return false;
            }
        }

        private static Office.XlChartType OfficeChartType(string type)
        {
            switch (type)
            {
                case "bar": return Office.XlChartType.xlBarClustered;
                case "line": return Office.XlChartType.xlLine;
                case "pie": return Office.XlChartType.xlPie;
                case "area": return Office.XlChartType.xlArea;
                default: return Office.XlChartType.xlColumnClustered;
            }
        }

        /// <summary>
        /// Writes validated categories/series into a native Word/PowerPoint chart's embedded
        /// workbook. This is the documented ChartData pattern: Activate opens the embedded
        /// Excel data window briefly (visible execution, consistent with OMNIX), the exact
        /// rectangle is written, SetSourceData bounds the chart to that rectangle so no default
        /// sample data survives, and the workbook is always closed again.
        /// </summary>
        // Word.Chart and PowerPoint.Chart share no common interop type in
        // Microsoft.Office.Core, so the chart is driven by late binding.
        // Every member used here exists on both host chart objects.
        private static object ChartGet(object target, string name)
        {
            return target.GetType().InvokeMember(name,
                System.Reflection.BindingFlags.GetProperty, null, target, null);
        }

        private static void ChartSet(object target, string name, object value)
        {
            target.GetType().InvokeMember(name,
                System.Reflection.BindingFlags.SetProperty, null, target,
                new[] { value });
        }

        private static object ChartCall(object target, string name, params object[] args)
        {
            return target.GetType().InvokeMember(name,
                System.Reflection.BindingFlags.InvokeMethod, null, target, args);
        }

        private static void FillChartData(object chart,
            OfficeCapabilityInputValidation.ChartSpec spec)
        {
            Excel.Workbook workbook = null;
            Excel.Worksheet sheet = null;
            object chartData = null;
            try
            {
                chartData = ChartGet(chart, "ChartData");
                ChartCall(chartData, "Activate");
                workbook = ChartGet(chartData, "Workbook") as Excel.Workbook;
                if (workbook == null)
                    throw new InvalidOperationException("Embedded chart workbook is unavailable.");
                sheet = workbook.Worksheets[1] as Excel.Worksheet;
                if (sheet == null)
                    throw new InvalidOperationException("Embedded chart worksheet is unavailable.");

                // Clear a bounded area larger than any accepted spec so default sample
                // categories/series cannot leak into the result.
                var clear = sheet.Range[sheet.Cells[1, 1],
                    sheet.Cells[OfficeCapabilityInputValidation.MaxChartCategories + 2,
                                OfficeCapabilityInputValidation.MaxChartSeries + 2]];
                clear.ClearContents();
                Release(clear);

                SetCell(sheet, 1, 1, "Category");
                for (int s = 0; s < spec.Series.Length; s++)
                    SetCell(sheet, 1, s + 2, spec.Series[s].Name);
                for (int c = 0; c < spec.Categories.Length; c++)
                {
                    SetCell(sheet, c + 2, 1, spec.Categories[c]);
                    for (int s = 0; s < spec.Series.Length; s++)
                        SetCell(sheet, c + 2, s + 2, spec.Series[s].Values[c]);
                }

                string lastColumn = ColumnLetter(spec.Series.Length + 1);
                int lastRow = spec.Categories.Length + 1;
                ChartCall(chart, "SetSourceData",
                    sheet.Name + "!$A$1:$" + lastColumn + "$" + lastRow,
                    Office.XlRowCol.xlColumns);
                ChartSet(chart, "PlotBy", Office.XlRowCol.xlColumns);
                if (spec.Title.Length > 0)
                {
                    ChartSet(chart, "HasTitle", true);
                    ChartSet(ChartGet(chart, "ChartTitle"), "Text", spec.Title);
                }
                else
                {
                    ChartSet(chart, "HasTitle", false);
                }
                ChartSet(chart, "HasLegend", spec.Series.Length > 1);
                ChartCall(chart, "Refresh");

                var series = ChartCall(chart, "SeriesCollection") as Office.SeriesCollection;
                int seriesCount = series == null ? -1 : series.Count;
                Release(series);
                if (seriesCount != spec.Series.Length)
                    throw new InvalidOperationException("Chart data read-back verification failed (series=" +
                                                        seriesCount + ", expected " + spec.Series.Length + ").");
                if (spec.Title.Length > 0)
                {
                    bool hasTitle = Convert.ToBoolean(ChartGet(chart, "HasTitle"),
                        CultureInfo.InvariantCulture);
                    string titleText = Convert.ToString(
                        ChartGet(ChartGet(chart, "ChartTitle"), "Text"),
                        CultureInfo.InvariantCulture);
                    if (!hasTitle || !string.Equals(titleText, spec.Title, StringComparison.Ordinal))
                        throw new InvalidOperationException("Chart title read-back verification failed.");
                }
            }
            finally
            {
                if (workbook != null)
                {
                    // SaveChanges=true: closing the embedded data workbook
                    // without saving discards the categories/series just written.
                    try { workbook.Close(true); } catch { }
                }
                Release(sheet);
                Release(workbook);
                Release(chartData);
            }
        }

        private static void SetCell(Excel.Worksheet sheet, int row, int column, object value)
        {
            var cell = (Excel.Range)sheet.Cells[row, column];
            try
            {
                // A category/series label starting with "=" (or +/@) must stay
                // text, not become a formula in the embedded workbook.
                if (value is string) cell.NumberFormat = "@";
                cell.Value2 = value;
            }
            finally { Release(cell); }
        }

        private static string ColumnLetter(int column)
        {
            string letter = "";
            while (column > 0)
            {
                int remainder = (column - 1) % 26;
                letter = (char)('A' + remainder) + letter;
                column = (column - 1) / 26;
            }
            return letter;
        }
    }
}
