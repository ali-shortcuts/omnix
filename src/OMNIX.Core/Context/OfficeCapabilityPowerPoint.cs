using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using Ppt = Microsoft.Office.Interop.PowerPoint;
using Office = Microsoft.Office.Core;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// PowerPoint capability expansion after the 55-capability audit
    /// (docs/CAPABILITY-COVERAGE.md): master/layout by name, master
    /// graphics, footer/slide-number, section rename/delete, shape
    /// grouping/ungrouping, alt text, picture crop, fa-RTL/en-LTR text
    /// direction, table merge/split/banding/row-height/column-width,
    /// chart title/legend/type/data-labels editing, notes append and
    /// direction, transition apply-to-all and a whitelisted animation
    /// setter. Reachable only through execute_office_capability, so the
    /// normal preview -> explicit confirmation -> document-scope checks
    /// apply unchanged; <see cref="DescribePreview"/> additionally
    /// validates every argument (pure whitelists in
    /// <see cref="PowerPointFidelity"/>) BEFORE confirmation and shows a
    /// concrete English + Persian preview. Every apply reads its result
    /// back and fails loudly when PowerPoint did not land it. Journal
    /// snapshots are captured by PowerPointHostAdapter through
    /// PowerPointFidelity.Classify; the few operations with no faithful
    /// snapshot (group/ungroup, merge/split, section rename/delete,
    /// transition apply-to-all, animation.set) honestly keep Reject
    /// disabled instead of pretending an undo exists.
    /// </summary>
    public static class OfficeCapabilityPowerPoint
    {
        public static IEnumerable<OfficeCapabilityDescriptor> Descriptors()
        {
            var x = new List<OfficeCapabilityDescriptor>();
            Add(x, "slide.layout_by_name", "Slides",
                "Apply a custom layout from the slide's own master by exact name (refuses missing/ambiguous names).",
                "slide,name");
            Add(x, "slide.follow_master_graphics", "Design",
                "Show or hide the slide master's graphics (logos/decoration) on one slide.",
                "slide,enabled=true|false");
            Add(x, "slide.footer", "Design",
                "Set one slide's footer text and visibility.",
                "slide,text,visible=true|false(optional)");
            Add(x, "slide.slide_number", "Design",
                "Show or hide the slide-number placeholder on one slide.",
                "slide,visible=true|false");
            Add(x, "section.rename", "Sections",
                "Rename a section header (slides are not moved).",
                "section,name");
            Add(x, "section.delete", "Sections",
                "Delete a section header only; its slides stay in the presentation.",
                "section");
            Add(x, "shape.group", "Shapes",
                "Group 2..50 named/indexed shapes on one slide (placeholders refused).",
                "slide,shapes[],name(optional)");
            Add(x, "shape.ungroup", "Shapes",
                "Ungroup a group shape back into its member shapes.",
                "slide,shape");
            Add(x, "shape.alt_text", "Shapes",
                "Set or clear a shape's alternative text for accessibility.",
                "slide,shape,altText");
            Add(x, "picture.crop", "Pictures",
                "Crop a picture by points from each edge.",
                "slide,shape,left(optional),right(optional),top(optional),bottom(optional)");
            Add(x, "text.direction", "Text",
                "Set shape text direction and alignment: rtl (Persian), ltr (English) or auto from the text script.",
                "slide,shape,direction=rtl|ltr|auto");
            Add(x, "table.merge_cells", "Tables",
                "Merge a rectangular block of table cells (at least two cells).",
                "slide,shape,startRow,startColumn,endRow,endColumn");
            Add(x, "table.split_cell", "Tables",
                "Split a merged table cell back into rows/columns.",
                "slide,shape,row,column,rows,columns");
            Add(x, "table.banding", "Tables",
                "Set table style flags: horizontal/vertical banding and first/last row/column emphasis.",
                "slide,shape,horizontal(optional),vertical(optional),firstRow(optional),lastRow(optional),firstColumn(optional),lastColumn(optional)");
            Add(x, "table.row_height", "Tables",
                "Set one table row's height in points.",
                "slide,shape,row,height");
            Add(x, "table.column_width", "Tables",
                "Set one table column's width in points.",
                "slide,shape,column,width");
            Add(x, "chart.title", "Charts",
                "Set a chart's title, or clear it with empty text.",
                "slide,shape,title");
            Add(x, "chart.legend", "Charts",
                "Show/hide a chart legend and optionally set its position.",
                "slide,shape,visible=true|false(optional),position=bottom|top|left|right(optional)");
            Add(x, "chart.type", "Charts",
                "Change a chart's type (column, bar, line, pie, area; pie needs one series).",
                "slide,shape,type=column|bar|line|pie|area");
            Add(x, "chart.data_labels", "Charts",
                "Show or hide data labels on every series of a chart.",
                "slide,shape,visible=true|false");
            Add(x, "notes.append", "Notes",
                "Append text to a slide's speaker notes without replacing them.",
                "slide,text");
            Add(x, "notes.direction", "Notes",
                "Set speaker-notes direction and alignment: rtl (Persian), ltr (English) or auto from the notes script.",
                "slide,direction=rtl|ltr|auto");
            Add(x, "transition.apply_all", "Transitions",
                "Apply one transition type and duration to EVERY slide in the presentation.",
                "type=none|fade|push|wipe|split|blinds|checkerboard|cover|dissolve,seconds(optional)");
            Add(x, "animation.set", "Animations",
                "Add one whitelisted animation effect to a shape with click/with/after trigger and duration.",
                "slide,shape,effect=fade|appear|fly|wipe|blinds|checkerboard|split|spin|growShrink|teeter,trigger=click|with|after(optional),seconds(optional)");
            return x;
        }

        private static void Add(List<OfficeCapabilityDescriptor> list,
            string id, string category, string description, string args)
        {
            list.Add(new OfficeCapabilityDescriptor
            {
                Host = HostType.PowerPoint, Id = id, Category = category,
                Description = description, Arguments = args
            });
        }

        private static string Short(string text)
        {
            string value = (text ?? "").Replace("\r", " ").Replace("\n", " ");
            return value.Length > 120
                ? value.Substring(0, 120) + "…[+" + (value.Length - 120) + " chars]"
                : value;
        }

        private static int SlideArg(JObject a)
        {
            return CapabilityArgs.I(a, "slide", 1, 1, 10000);
        }

        /// <summary>Strict string argument: CapabilityArgs.S stringifies
        /// any JSON token, so {"text":{...}} would otherwise be written
        /// into the deck as JSON text. A text/name argument must arrive
        /// as a string (numbers/booleans stay lenient only where the
        /// numeric/boolean parsers judge them).</summary>
        private static string TextArg(JObject a, string key,
            string fallback = "")
        {
            var token = a == null ? null : a[key];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            if (token.Type != JTokenType.String)
                throw new ArgumentException(key + " must be a string.");
            return (string)token;
        }

        private static string ShapeArg(JObject a)
        {
            // Name (string) or one-based index (integer), as elsewhere.
            var token = a == null ? null : a["shape"];
            if (token != null && token.Type != JTokenType.Null &&
                token.Type != JTokenType.String &&
                token.Type != JTokenType.Integer)
                throw new ArgumentException(
                    "shape must be a shape name or index.");
            string shape = (token == null ||
                token.Type == JTokenType.Null
                ? "" : token.ToString()).Trim();
            if (shape.Length == 0 || shape.Length > 255)
                throw new ArgumentException(
                    "shape is required (name or one-based index, max 255 characters).");
            return shape;
        }

        /// <summary>Pre-confirmation validation + concrete bilingual
        /// (English/Persian) preview for the expansion capabilities.
        /// Returns null for capabilities owned elsewhere; throws
        /// ArgumentException before confirmation on invalid input.</summary>
        public static string DescribePreview(string id, JObject a)
        {
            a = a ?? new JObject();
            switch (id)
            {
                case "slide.layout_by_name":
                {
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    return "Apply layout '" + name + "' from slide " +
                        SlideArg(a) + "'s own master to that slide. / " +
                        "چیدمان «" + name + "» از مستر خود اسلاید " +
                        SlideArg(a) + " روی همان اسلاید اعمال می‌شود.";
                }
                case "slide.follow_master_graphics":
                {
                    bool enabled = CapabilityArgs.B(a, "enabled", true);
                    return (enabled ? "Show" : "Hide") +
                        " master graphics on slide " + SlideArg(a) +
                        ". / گرافیک مستر در اسلاید " + SlideArg(a) +
                        (enabled ? " نمایش داده می‌شود." : " پنهان می‌شود.");
                }
                case "slide.footer":
                {
                    string text = PowerPointFidelity.ValidatePlainText(
                        TextArg(a, "text", ""), "text");
                    if (text.Length > 200)
                        throw new ArgumentException(
                            "text must be at most 200 characters.");
                    bool visible = CapabilityArgs.Has(a, "visible")
                        ? CapabilityArgs.B(a, "visible")
                        : text.Length > 0;
                    return "Set slide " + SlideArg(a) + " footer to '" +
                        Short(text) + "' (" + (visible ? "visible" : "hidden") +
                        "). / پانویس اسلاید " + SlideArg(a) + " به «" +
                        Short(text) + "» تنظیم می‌شود (" +
                        (visible ? "نمایان" : "پنهان") + ").";
                }
                case "slide.slide_number":
                {
                    bool visible = CapabilityArgs.B(a, "visible", true);
                    return (visible ? "Show" : "Hide") +
                        " the slide number on slide " + SlideArg(a) +
                        ". / شماره اسلاید در اسلاید " + SlideArg(a) +
                        (visible ? " نمایش داده می‌شود." : " پنهان می‌شود.");
                }
                case "section.rename":
                {
                    int section = CapabilityArgs.I(a, "section", 1, 1, 10000);
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    return "Rename section " + section + " to '" + name +
                        "' (slides do not move). / نام بخش " + section +
                        " به «" + name + "» تغییر می‌کند (اسلایدها جابه‌جا نمی‌شوند).";
                }
                case "section.delete":
                {
                    int section = CapabilityArgs.I(a, "section", 1, 1, 10000);
                    return "Delete the header of section " + section +
                        " only; its slides stay in the presentation. / " +
                        "فقط سربرگ بخش " + section +
                        " حذف می‌شود؛ اسلایدهای آن در ارائه می‌مانند.";
                }
                case "shape.group":
                {
                    string[] shapes =
                        PowerPointFidelity.ValidateGroupShapes(a);
                    string name = TextArg(a, "name", "").Trim();
                    if (name.Length > 0)
                        PowerPointFidelity.ValidateBoundedName(
                            name, "name", 255);
                    return "Group " + shapes.Length + " shapes (" +
                        string.Join(", ", shapes) + ") on slide " +
                        SlideArg(a) + ". / " + shapes.Length +
                        " شکل در اسلاید " + SlideArg(a) + " گروه می‌شوند.";
                }
                case "shape.ungroup":
                    return "Ungroup shape '" + ShapeArg(a) + "' on slide " +
                        SlideArg(a) + ". / گروه شکل «" + ShapeArg(a) +
                        "» در اسلاید " + SlideArg(a) + " باز می‌شود.";
                case "shape.alt_text":
                {
                    string alt = PowerPointFidelity.ValidatePlainText(
                        TextArg(a, "altText", ""), "altText").Trim();
                    if (alt.Length > 1000)
                        throw new ArgumentException(
                            "altText must be at most 1000 characters.");
                    return "Set alternative text of shape '" + ShapeArg(a) +
                        "' on slide " + SlideArg(a) + " to '" + Short(alt) +
                        "'. / متن جایگزین شکل «" + ShapeArg(a) +
                        "» در اسلاید " + SlideArg(a) + " تنظیم می‌شود.";
                }
                case "picture.crop":
                    PowerPointFidelity.ValidateCropArgs(a);
                    return "Crop picture '" + ShapeArg(a) + "' on slide " +
                        SlideArg(a) + " (points: left=" +
                        CapabilityArgs.S(a, "left", "-") + ", right=" +
                        CapabilityArgs.S(a, "right", "-") + ", top=" +
                        CapabilityArgs.S(a, "top", "-") + ", bottom=" +
                        CapabilityArgs.S(a, "bottom", "-") +
                        "). / تصویر «" + ShapeArg(a) + "» در اسلاید " +
                        SlideArg(a) + " برش داده می‌شود.";
                case "text.direction":
                {
                    string direction = PowerPointFidelity.DirectionArg(a);
                    return "Set text direction of shape '" + ShapeArg(a) +
                        "' on slide " + SlideArg(a) + " to " + direction +
                        " (rtl = Persian right-aligned, ltr = English " +
                        "left-aligned, auto = from the text script). / " +
                        "جهت متن شکل «" + ShapeArg(a) + "» در اسلاید " +
                        SlideArg(a) + " روی " + direction + " تنظیم می‌شود.";
                }
                case "table.merge_cells":
                {
                    int[] rect =
                        PowerPointFidelity.ValidateMergeRectangle(a);
                    return "Merge table cells R" + rect[0] + "C" + rect[1] +
                        ":R" + rect[2] + "C" + rect[3] + " of shape '" +
                        ShapeArg(a) + "' on slide " + SlideArg(a) +
                        ". Text outside the top-left cell may be hidden " +
                        "by PowerPoint. / سلول‌های جدول در اسلاید " +
                        SlideArg(a) + " ادغام می‌شوند.";
                }
                case "table.split_cell":
                {
                    int row = CapabilityArgs.I(a, "row", 1, 1, 75);
                    int column = CapabilityArgs.I(a, "column", 1, 1, 75);
                    int rows = CapabilityArgs.I(a, "rows", 1, 1, 75);
                    int columns = CapabilityArgs.I(a, "columns", 1, 1, 75);
                    if (rows == 1 && columns == 1)
                        throw new ArgumentException(
                            "rows/columns must split the cell into at least two cells.");
                    return "Split merged cell R" + row + "C" + column +
                        " of shape '" + ShapeArg(a) + "' on slide " +
                        SlideArg(a) + " into " + rows + "x" + columns +
                        ". / سلول ادغام‌شده جدول در اسلاید " + SlideArg(a) +
                        " جدا می‌شود.";
                }
                case "table.banding":
                    PowerPointFidelity.ValidateBandingArgs(a);
                    return "Set table style flags of shape '" + ShapeArg(a) +
                        "' on slide " + SlideArg(a) + ": " +
                        CapabilityArgs.PreviewDetail(id, a) +
                        " / پرچم‌های سبک جدول در اسلاید " + SlideArg(a) +
                        " تنظیم می‌شود.";
                case "table.row_height":
                {
                    int row = CapabilityArgs.I(a, "row", 1, 1, 75);
                    double height = CapabilityArgs.D(a, "height", 0, 1, 2000);
                    return "Set row " + row + " height of table '" +
                        ShapeArg(a) + "' on slide " + SlideArg(a) + " to " +
                        height.ToString(CultureInfo.InvariantCulture) +
                        " points. / ارتفاع ردیف " + row + " جدول در اسلاید " +
                        SlideArg(a) + " تنظیم می‌شود.";
                }
                case "table.column_width":
                {
                    int column = CapabilityArgs.I(a, "column", 1, 1, 75);
                    double width = CapabilityArgs.D(a, "width", 0, 1, 5000);
                    return "Set column " + column + " width of table '" +
                        ShapeArg(a) + "' on slide " + SlideArg(a) + " to " +
                        width.ToString(CultureInfo.InvariantCulture) +
                        " points. / عرض ستون " + column + " جدول در اسلاید " +
                        SlideArg(a) + " تنظیم می‌شود.";
                }
                case "chart.title":
                {
                    string title = PowerPointFidelity.ValidatePlainText(
                        TextArg(a, "title", ""), "title").Trim();
                    if (title.Length > 200)
                        throw new ArgumentException(
                            "title must be at most 200 characters.");
                    return (title.Length > 0
                        ? "Set chart '" + ShapeArg(a) + "' title on slide " +
                          SlideArg(a) + " to '" + Short(title) + "'."
                        : "Clear the title of chart '" + ShapeArg(a) +
                          "' on slide " + SlideArg(a) + ".") +
                        " / شمارهٔ اسلاید " + SlideArg(a) +
                        " تنظیم می‌شود.";
                }
                case "chart.legend":
                {
                    if (!CapabilityArgs.Has(a, "visible") &&
                        CapabilityArgs.S(a, "position", "").Length == 0)
                        throw new ArgumentException(
                            "chart.legend needs visible and/or position.");
                    bool? visible = CapabilityArgs.Has(a, "visible")
                        ? (bool?)CapabilityArgs.B(a, "visible") : null;
                    string position =
                        CapabilityArgs.S(a, "position", "").Trim();
                    if (position.Length > 0)
                        PowerPointFidelity.LegendPositionValue(position);
                    if (visible.HasValue && !visible.Value &&
                        position.Length > 0)
                        throw new ArgumentException(
                            "position cannot be set while hiding the legend.");
                    return "Set chart '" + ShapeArg(a) + "' legend on slide " +
                        SlideArg(a) + " (visible=" +
                        (visible.HasValue ? visible.Value.ToString() : "-") +
                        ", position=" + (position.Length > 0 ? position : "-") +
                        "). / راهنمای نمودار در اسلاید " + SlideArg(a) +
                        " تنظیم می‌شود.";
                }
                case "chart.type":
                {
                    string type = CapabilityArgs.S(a, "type", "");
                    PowerPointFidelity.ChartTypeValue(type);
                    return "Change chart '" + ShapeArg(a) + "' on slide " +
                        SlideArg(a) + " to type " +
                        type.Trim().ToLowerInvariant() +
                        ". / نوع نمودار در اسلاید " + SlideArg(a) +
                        " تغییر می‌کند.";
                }
                case "chart.data_labels":
                {
                    bool visible = CapabilityArgs.B(a, "visible", true);
                    return (visible ? "Show" : "Hide") +
                        " data labels on every series of chart '" +
                        ShapeArg(a) + "' on slide " + SlideArg(a) +
                        ". / برچسب داده‌های نمودار در اسلاید " +
                        SlideArg(a) + (visible ? " نمایش داده می‌شود." : " پنهان می‌شود.");
                }
                case "notes.append":
                {
                    string text = PowerPointFidelity.ValidatePlainText(
                        TextArg(a, "text", ""), "text");
                    // AppendNotesText rejects whitespace-only at apply;
                    // preview must reject it before confirmation too.
                    if (text.Trim().Length == 0 || text.Length > 10000)
                        throw new ArgumentException(
                            "text is required (1..10000 characters).");
                    return "Append to the speaker notes of slide " +
                        SlideArg(a) + " (existing notes are kept): '" +
                        Short(text) + "' / به یادداشت سخنران اسلاید " +
                        SlideArg(a) + " افزوده می‌شود (یادداشت موجود می‌ماند).";
                }
                case "notes.direction":
                {
                    string direction = PowerPointFidelity.DirectionArg(a);
                    return "Set speaker-notes direction of slide " +
                        SlideArg(a) + " to " + direction +
                        " (rtl = Persian, ltr = English, auto = from " +
                        "the notes script). / جهت یادداشت سخنران اسلاید " +
                        SlideArg(a) + " روی " + direction + " تنظیم می‌شود.";
                }
                case "transition.apply_all":
                {
                    string type = PowerPointFidelity.ValidateTransitionType(
                        CapabilityArgs.S(a, "type", "fade"));
                    if (CapabilityArgs.Has(a, "seconds"))
                        CapabilityArgs.D(a, "seconds", 1, 0, 60);
                    return "Apply the " + type + " transition to EVERY " +
                        "slide in this presentation" +
                        (CapabilityArgs.Has(a, "seconds")
                            ? " (" + CapabilityArgs.S(a, "seconds", "") +
                              " seconds)" : "") +
                        ". This overwrites each slide's current " +
                        "transition. / گذار " + type +
                        " روی همه اسلایدهای این ارائه اعمال می‌شود و " +
                        "گذار فعلی هر اسلاید را بازنویسی می‌کند.";
                }
                case "animation.set":
                {
                    string effect = PowerPointFidelity.ValidateAnimationEffect(
                        CapabilityArgs.S(a, "effect", ""));
                    string trigger = PowerPointFidelity.ValidateAnimationTrigger(
                        CapabilityArgs.S(a, "trigger", "after"));
                    if (CapabilityArgs.Has(a, "seconds"))
                        CapabilityArgs.D(a, "seconds", 1, 0, 60);
                    return "Add the " + effect + " animation to shape '" +
                        ShapeArg(a) + "' on slide " + SlideArg(a) +
                        " (trigger: " + trigger + "). / انیمیشن " + effect +
                        " به شکل «" + ShapeArg(a) + "» در اسلاید " +
                        SlideArg(a) + " افزوده می‌شود.";
                }
                default:
                    return null;
            }
        }

        // ---- COM apply -----------------------------------------------------

        private static Ppt.Slide Slide(Ppt.Presentation pres, JObject a)
        {
            return pres.Slides[CapabilityArgs.I(a, "slide", 1, 1,
                pres.Slides.Count)];
        }

        private static Ppt.Shape ResolveShape(Ppt.Slide slide, string raw)
        {
            string entry = (raw ?? "").Trim();
            int index;
            if (HostGuards.TryParseIntArg(entry, out index))
            {
                if (index < 1 || index > slide.Shapes.Count)
                    throw new ArgumentException("shape index must be between 1 and " +
                        slide.Shapes.Count + ".");
                return slide.Shapes[index];
            }
            if (entry.Length == 0)
                throw new ArgumentException("Missing shape.");
            try { return slide.Shapes[entry]; }
            catch (Exception)
            {
                throw new InvalidOperationException(
                    "Shape not found on this slide: " + entry);
            }
        }

        private static Ppt.Shape Shape(Ppt.Presentation pres, JObject a)
        {
            return ResolveShape(Slide(pres, a), ShapeArg(a));
        }

        private static Ppt.Shape RequireTable(Ppt.Shape shape)
        {
            if (shape.HasTable != Office.MsoTriState.msoTrue)
                throw new InvalidOperationException("Shape is not a table.");
            return shape;
        }

        private static object RequireChart(Ppt.Shape shape)
        {
            if (shape.HasChart != Office.MsoTriState.msoTrue)
                throw new InvalidOperationException("Shape is not a chart.");
            return shape.Chart;
        }

        private static bool Near(double x, double y)
        {
            return Math.Abs(x - y) <= 0.5;
        }

        private static bool Near(double x, double y, double tolerance)
        {
            return Math.Abs(x - y) <= tolerance;
        }

        // PowerPoint's Cell (PIA 15) has no
        // MergeWidth/MergeHeight: its only properties are
        // Application, Borders, Parent, Selected and Shape, with
        // Merge/Split methods. A merged cell's span is therefore
        // read back geometrically: the cell Shape's Width/Height
        // must equal the summed Columns/Rows grid sizes it covers.
        // Returns false when the geometry matches no grid span, so
        // callers can fail closed instead of guessing a span.
        private static bool TryCellSpan(Ppt.Table table, int row,
            int column, out int spanRows, out int spanColumns)
        {
            spanRows = 0;
            spanColumns = 0;
            var cellShape = table.Cell(row, column).Shape;
            double width = cellShape.Width;
            double height = cellShape.Height;
            double sum = 0;
            for (int c = column; c <= table.Columns.Count; c++)
            {
                sum += table.Columns[c].Width;
                if (Near(sum, width, Math.Max(1.0, width * 0.005)))
                { spanColumns = c - column + 1; break; }
                if (sum > width + 1.0) break;
            }
            sum = 0;
            for (int r = row; r <= table.Rows.Count; r++)
            {
                sum += table.Rows[r].Height;
                if (Near(sum, height, Math.Max(1.0, height * 0.005)))
                { spanRows = r - row + 1; break; }
                if (sum > height + 1.0) break;
            }
            return spanRows > 0 && spanColumns > 0;
        }

        private static void Verify(bool condition, string what)
        {
            if (!condition)
                throw new InvalidOperationException(what +
                    " read-back verification failed; inspect the slide before retrying.");
        }

        // Word/PowerPoint chart objects share no common interop type in
        // Microsoft.Office.Core, so chart editing uses the same late
        // binding as OfficeCapabilityMedia.FillChartData.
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

        /// <summary>Apply rtl/ltr to a text shape: paragraph alignment
        /// plus the TextFrame2 paragraph direction, so Persian text is
        /// genuinely right-to-left (not only right-aligned) and English
        /// text genuinely left-to-right. Returns the resolved direction.</summary>
        internal static string ApplyTextDirection(Ppt.Shape shape,
                                                  string requested)
        {
            if (shape.HasTextFrame != Office.MsoTriState.msoTrue)
                throw new InvalidOperationException("Shape has no text frame.");
            string sample = "";
            try { sample = shape.TextFrame.TextRange.Text ?? ""; } catch { }
            string direction = PowerPointFidelity.ResolveDirection(
                requested, sample);
            bool rtl = direction == "rtl";
            shape.TextFrame.TextRange.ParagraphFormat.Alignment = rtl
                ? Ppt.PpParagraphAlignment.ppAlignRight
                : Ppt.PpParagraphAlignment.ppAlignLeft;
            try
            {
                shape.TextFrame2.TextRange.ParagraphFormat.TextDirection = rtl
                    ? Office.MsoTextDirection.msoTextDirectionRightToLeft
                    : Office.MsoTextDirection.msoTextDirectionLeftToRight;
            }
            catch { /* alignment landed; direction read-back decides */ }
            var alignment = shape.TextFrame.TextRange.ParagraphFormat.Alignment;
            Verify(alignment == (rtl
                ? Ppt.PpParagraphAlignment.ppAlignRight
                : Ppt.PpParagraphAlignment.ppAlignLeft), "Text direction");
            int read = ReadTextDirection(shape);
            if (read >= 0)
                Verify(read == (rtl ? 1 : 0), "Text direction");
            return direction;
        }

        /// <summary>0 = LTR, 1 = RTL, -1 = unreadable.</summary>
        internal static int ReadTextDirection(Ppt.Shape shape)
        {
            try
            {
                var direction = shape.TextFrame2.TextRange
                    .ParagraphFormat.TextDirection;
                if (direction ==
                    Office.MsoTextDirection.msoTextDirectionRightToLeft)
                    return 1;
                if (direction ==
                    Office.MsoTextDirection.msoTextDirectionLeftToRight)
                    return 0;
                return -1;
            }
            catch { return -1; }
        }

        internal static Office.MsoAutoShapeType MapAutoShape(string type)
        {
            switch (PowerPointFidelity.ValidateAutoShapeType(type))
            {
                case "ellipse": return Office.MsoAutoShapeType.msoShapeOval;
                case "roundedrectangle":
                    return Office.MsoAutoShapeType.msoShapeRoundedRectangle;
                case "arrow": return Office.MsoAutoShapeType.msoShapeRightArrow;
                case "leftarrow": return Office.MsoAutoShapeType.msoShapeLeftArrow;
                case "uparrow": return Office.MsoAutoShapeType.msoShapeUpArrow;
                case "downarrow": return Office.MsoAutoShapeType.msoShapeDownArrow;
                case "triangle":
                    return Office.MsoAutoShapeType.msoShapeIsoscelesTriangle;
                case "diamond": return Office.MsoAutoShapeType.msoShapeDiamond;
                case "pentagon":
                    return Office.MsoAutoShapeType.msoShapeRegularPentagon;
                case "hexagon": return Office.MsoAutoShapeType.msoShapeHexagon;
                case "octagon": return Office.MsoAutoShapeType.msoShapeOctagon;
                case "heart": return Office.MsoAutoShapeType.msoShapeHeart;
                case "cloud": return Office.MsoAutoShapeType.msoShapeCloud;
                case "sun": return Office.MsoAutoShapeType.msoShapeSun;
                case "moon": return Office.MsoAutoShapeType.msoShapeMoon;
                case "chevron": return Office.MsoAutoShapeType.msoShapeChevron;
                case "cube": return Office.MsoAutoShapeType.msoShapeCube;
                case "cylinder": return Office.MsoAutoShapeType.msoShapeCan;
                case "donut": return Office.MsoAutoShapeType.msoShapeDonut;
                case "parallelogram":
                    return Office.MsoAutoShapeType.msoShapeParallelogram;
                case "trapezoid":
                    return Office.MsoAutoShapeType.msoShapeTrapezoid;
                case "cross": return Office.MsoAutoShapeType.msoShapeCross;
                default: return Office.MsoAutoShapeType.msoShapeRectangle;
            }
        }

        private static Ppt.PpEntryEffect TransitionEffect(string type)
        {
            switch (PowerPointFidelity.ValidateTransitionType(type))
            {
                case "none": return Ppt.PpEntryEffect.ppEffectNone;
                case "push": return Ppt.PpEntryEffect.ppEffectPushLeft;
                case "wipe": return Ppt.PpEntryEffect.ppEffectWipeRight;
                case "split":
                    return Ppt.PpEntryEffect.ppEffectSplitHorizontalOut;
                case "blinds":
                    return Ppt.PpEntryEffect.ppEffectBlindsHorizontal;
                case "checkerboard":
                    return Ppt.PpEntryEffect.ppEffectCheckerboardAcross;
                case "cover": return Ppt.PpEntryEffect.ppEffectCoverLeft;
                case "dissolve": return Ppt.PpEntryEffect.ppEffectDissolve;
                default: return Ppt.PpEntryEffect.ppEffectFadeSmoothly;
            }
        }

        private static Ppt.MsoAnimEffect AnimationEffect(string effect)
        {
            switch (PowerPointFidelity.ValidateAnimationEffect(effect))
            {
                case "appear": return Ppt.MsoAnimEffect.msoAnimEffectAppear;
                case "fly": return Ppt.MsoAnimEffect.msoAnimEffectFly;
                case "wipe": return Ppt.MsoAnimEffect.msoAnimEffectWipe;
                case "blinds": return Ppt.MsoAnimEffect.msoAnimEffectBlinds;
                case "checkerboard":
                    return Ppt.MsoAnimEffect.msoAnimEffectCheckerboard;
                case "split": return Ppt.MsoAnimEffect.msoAnimEffectSplit;
                case "spin": return Ppt.MsoAnimEffect.msoAnimEffectSpin;
                case "growshrink":
                    return Ppt.MsoAnimEffect.msoAnimEffectGrowShrink;
                case "teeter": return Ppt.MsoAnimEffect.msoAnimEffectTeeter;
                default: return Ppt.MsoAnimEffect.msoAnimEffectFade;
            }
        }

        public static bool TryApplyPowerPoint(Ppt.Application app,
                                              string id, JObject a)
        {
            var pres = CapabilityArgs.ActivePresentation(app);
            if (pres == null)
                throw new InvalidOperationException("No active presentation.");
            // Re-validate exactly what the preview validated, so a stale
            // or hand-built arguments payload cannot bypass the whitelist.
            if (DescribePreview(id, a) == null) return false;

            switch (id)
            {
                case "slide.layout_by_name":
                {
                    var slide = Slide(pres, a);
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    var layouts = slide.Master.CustomLayouts;
                    Ppt.CustomLayout match = null;
                    int matches = 0;
                    for (int i = 1; i <= layouts.Count; i++)
                        if (string.Equals(layouts[i].Name, name,
                                StringComparison.OrdinalIgnoreCase))
                        { match = layouts[i]; matches++; }
                    if (matches == 0)
                        throw new InvalidOperationException("Layout '" + name +
                            "' does not exist in this slide's master.");
                    if (matches > 1)
                        throw new InvalidOperationException("Layout name '" +
                            name + "' is ambiguous in this slide's master (" +
                            matches + " layouts); use slide.layout by index.");
                    slide.CustomLayout = match;
                    Verify(string.Equals(slide.CustomLayout.Name, match.Name,
                        StringComparison.Ordinal), "Layout");
                    return true;
                }
                case "slide.follow_master_graphics":
                {
                    var slide = Slide(pres, a);
                    bool enabled = CapabilityArgs.B(a, "enabled", true);
                    slide.DisplayMasterShapes = enabled
                        ? Office.MsoTriState.msoTrue
                        : Office.MsoTriState.msoFalse;
                    Verify((slide.DisplayMasterShapes ==
                            Office.MsoTriState.msoTrue) == enabled,
                        "Master graphics");
                    return true;
                }
                case "slide.footer":
                {
                    var slide = Slide(pres, a);
                    string text = TextArg(a, "text", "");
                    bool visible = CapabilityArgs.Has(a, "visible")
                        ? CapabilityArgs.B(a, "visible") : text.Length > 0;
                    var footer = slide.HeadersFooters.Footer;
                    footer.Text = text;
                    footer.Visible = visible
                        ? Office.MsoTriState.msoTrue
                        : Office.MsoTriState.msoFalse;
                    // SameText, not ordinal: PowerPoint round-trips
                    // paragraph breaks as \r whatever was written.
                    Verify(PowerPointFidelity.SameText(
                            footer.Text ?? "", text) &&
                        (footer.Visible == Office.MsoTriState.msoTrue) ==
                            visible, "Footer");
                    return true;
                }
                case "slide.slide_number":
                {
                    var slide = Slide(pres, a);
                    bool visible = CapabilityArgs.B(a, "visible", true);
                    var number = slide.HeadersFooters.SlideNumber;
                    number.Visible = visible
                        ? Office.MsoTriState.msoTrue
                        : Office.MsoTriState.msoFalse;
                    Verify((number.Visible ==
                            Office.MsoTriState.msoTrue) == visible,
                        "Slide number");
                    return true;
                }
                case "section.rename":
                {
                    var sections = pres.SectionProperties;
                    int section = CapabilityArgs.I(a, "section", 1, 1,
                        sections.Count);
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    for (int i = 1; i <= sections.Count; i++)
                        if (i != section && string.Equals(sections.Name(i),
                                name, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "A section named '" + name + "' already exists.");
                    // Late binding: SectionProperties.Rename is absent
                    // from some interop versions; fail honestly there
                    // instead of failing the whole build.
                    try
                    {
                        sections.GetType().InvokeMember("Rename",
                            System.Reflection.BindingFlags.InvokeMethod,
                            null, sections, new object[] { section, name });
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            "Section rename is not available in this " +
                            "PowerPoint version: " + ex.Message, ex);
                    }
                    Verify(string.Equals(sections.Name(section), name,
                        StringComparison.Ordinal), "Section rename");
                    return true;
                }
                case "section.delete":
                {
                    var sections = pres.SectionProperties;
                    int section = CapabilityArgs.I(a, "section", 1, 1,
                        sections.Count);
                    int beforeSections = sections.Count;
                    int beforeSlides = pres.Slides.Count;
                    try
                    {
                        // deleteSlides=false: header only, slides stay.
                        sections.GetType().InvokeMember("Delete",
                            System.Reflection.BindingFlags.InvokeMethod,
                            null, sections, new object[] { section, false });
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            "Section delete is not available in this " +
                            "PowerPoint version: " + ex.Message, ex);
                    }
                    Verify(sections.Count == beforeSections - 1 &&
                        pres.Slides.Count == beforeSlides, "Section delete");
                    return true;
                }
                case "shape.group":
                {
                    var slide = Slide(pres, a);
                    string[] entries =
                        PowerPointFidelity.ValidateGroupShapes(a);
                    var indices = new object[entries.Length];
                    var seenIds = new HashSet<int>();
                    for (int i = 0; i < entries.Length; i++)
                    {
                        var member = ResolveShape(slide, entries[i]);
                        if (member.Type == Office.MsoShapeType.msoPlaceholder)
                            throw new InvalidOperationException(
                                "Placeholder shapes cannot be grouped ('" +
                                member.Name + "'); group ordinary shapes only.");
                        int shapeId;
                        try { shapeId = member.Id; } catch { shapeId = 0; }
                        if (shapeId != 0 && !seenIds.Add(shapeId))
                            throw new ArgumentException(
                                "The same shape appears twice in shapes.");
                        indices[i] = member.ZOrderPosition;
                    }
                    int before = slide.Shapes.Count;
                    var group = slide.Shapes.Range(indices).Group();
                    string name = TextArg(a, "name", "").Trim();
                    if (name.Length > 0) group.Name = name;
                    try { group.Select(); } catch { }
                    Verify(group.Type == Office.MsoShapeType.msoGroup &&
                        group.GroupItems.Count == entries.Length &&
                        slide.Shapes.Count == before - entries.Length + 1 &&
                        // A duplicate name is silently uniquified by
                        // PowerPoint; the requested name must land.
                        (name.Length == 0 || string.Equals(group.Name,
                            name, StringComparison.Ordinal)),
                        "Group");
                    return true;
                }
                case "shape.ungroup":
                {
                    var slide = Slide(pres, a);
                    var shape = Shape(pres, a);
                    if (shape.Type != Office.MsoShapeType.msoGroup)
                        throw new InvalidOperationException(
                            "Shape is not a group.");
                    int members = shape.GroupItems.Count;
                    int before = slide.Shapes.Count;
                    var range = shape.Ungroup();
                    Verify(range.Count == members &&
                        slide.Shapes.Count == before - 1 + members,
                        "Ungroup");
                    return true;
                }
                case "shape.alt_text":
                {
                    var shape = Shape(pres, a);
                    string alt = TextArg(a, "altText", "").Trim();
                    shape.AlternativeText = alt;
                    Verify(PowerPointFidelity.SameText(
                        shape.AlternativeText ?? "", alt),
                        "Alternative text");
                    return true;
                }
                case "picture.crop":
                {
                    var shape = Shape(pres, a);
                    if (shape.Type != Office.MsoShapeType.msoPicture &&
                        shape.Type != Office.MsoShapeType.msoLinkedPicture)
                        throw new InvalidOperationException(
                            "Shape is not a picture.");
                    var format = shape.PictureFormat;
                    double left = CapabilityArgs.Has(a, "left")
                        ? CapabilityArgs.D(a, "left", 0, 0, 5000)
                        : format.CropLeft;
                    double right = CapabilityArgs.Has(a, "right")
                        ? CapabilityArgs.D(a, "right", 0, 0, 5000)
                        : format.CropRight;
                    double top = CapabilityArgs.Has(a, "top")
                        ? CapabilityArgs.D(a, "top", 0, 0, 5000)
                        : format.CropTop;
                    double bottom = CapabilityArgs.Has(a, "bottom")
                        ? CapabilityArgs.D(a, "bottom", 0, 0, 5000)
                        : format.CropBottom;
                    if (left + right >= shape.Width + format.CropLeft +
                            format.CropRight ||
                        top + bottom >= shape.Height + format.CropTop +
                            format.CropBottom)
                        throw new ArgumentException(
                            "Crop would remove the whole picture.");
                    if (CapabilityArgs.Has(a, "left")) format.CropLeft = (float)left;
                    if (CapabilityArgs.Has(a, "right")) format.CropRight = (float)right;
                    if (CapabilityArgs.Has(a, "top")) format.CropTop = (float)top;
                    if (CapabilityArgs.Has(a, "bottom"))
                        format.CropBottom = (float)bottom;
                    Verify(Near(format.CropLeft, left) &&
                        Near(format.CropRight, right) &&
                        Near(format.CropTop, top) &&
                        Near(format.CropBottom, bottom), "Picture crop");
                    return true;
                }
                case "text.direction":
                    ApplyTextDirection(Shape(pres, a),
                        PowerPointFidelity.DirectionArg(a));
                    return true;
                case "table.merge_cells":
                {
                    var shape = RequireTable(Shape(pres, a));
                    int[] rect =
                        PowerPointFidelity.ValidateMergeRectangle(a);
                    var table = shape.Table;
                    if (rect[2] > table.Rows.Count ||
                        rect[3] > table.Columns.Count)
                        throw new ArgumentException(
                            "Merge rectangle exceeds the table (" +
                            table.Rows.Count + "x" + table.Columns.Count + ").");
                    var cell = table.Cell(rect[0], rect[1]);
                    int gridRows = table.Rows.Count;
                    int gridColumns = table.Columns.Count;
                    double expectedWidth = 0;
                    for (int c = rect[1]; c <= rect[3]; c++)
                        expectedWidth += table.Columns[c].Width;
                    double expectedHeight = 0;
                    for (int r = rect[0]; r <= rect[2]; r++)
                        expectedHeight += table.Rows[r].Height;
                    float originLeft = cell.Shape.Left;
                    float originTop = cell.Shape.Top;
                    cell.Merge(table.Cell(rect[2], rect[3]));
                    // No Cell.MergeWidth/MergeHeight exists (see
                    // TryCellSpan): verify the merged cell's Shape
                    // now covers exactly the rectangle's grid size,
                    // at the same origin, with the grid unchanged.
                    var mergedShape = table.Cell(rect[0], rect[1]).Shape;
                    Verify(table.Rows.Count == gridRows &&
                        table.Columns.Count == gridColumns &&
                        Near(mergedShape.Left, originLeft, 1.0) &&
                        Near(mergedShape.Top, originTop, 1.0) &&
                        Near(mergedShape.Width, expectedWidth,
                            Math.Max(1.0, expectedWidth * 0.01)) &&
                        Near(mergedShape.Height, expectedHeight,
                            Math.Max(1.0, expectedHeight * 0.01)),
                        "Table merge");
                    return true;
                }
                case "table.split_cell":
                {
                    var shape = RequireTable(Shape(pres, a));
                    var table = shape.Table;
                    int row = CapabilityArgs.I(a, "row", 1, 1,
                        table.Rows.Count);
                    int column = CapabilityArgs.I(a, "column", 1, 1,
                        table.Columns.Count);
                    int rows = CapabilityArgs.I(a, "rows", 1, 1, 75);
                    int columns = CapabilityArgs.I(a, "columns", 1, 1, 75);
                    var cell = table.Cell(row, column);
                    if (rows == 1 && columns == 1)
                        throw new ArgumentException(
                            "rows/columns must split the cell into at least two cells.");
                    // No Cell.MergeWidth/MergeHeight exists (see
                    // TryCellSpan): derive the merged span from the
                    // cell Shape geometry, and refuse to split when
                    // that geometry matches no grid span.
                    int spanRows, spanColumns;
                    if (!TryCellSpan(table, row, column,
                            out spanRows, out spanColumns))
                        throw new InvalidOperationException(
                            "Cell R" + row + "C" + column +
                            " span cannot be determined from the " +
                            "table geometry; refusing to split.");
                    if (spanColumns <= 1 && spanRows <= 1)
                        throw new InvalidOperationException(
                            "Cell R" + row + "C" + column +
                            " is not merged; nothing to split.");
                    if (rows > spanRows || columns > spanColumns)
                        throw new ArgumentException(
                            "Split " + rows + "x" + columns +
                            " exceeds the merged cell (" + spanRows +
                            "x" + spanColumns + ").");
                    int gridRows = table.Rows.Count;
                    int gridColumns = table.Columns.Count;
                    float originLeft = cell.Shape.Left;
                    float originTop = cell.Shape.Top;
                    float mergedWidth = cell.Shape.Width;
                    float mergedHeight = cell.Shape.Height;
                    cell.Split(rows, columns);
                    var splitShape = table.Cell(row, column).Shape;
                    // The top-left subcell covers 1/columns of the
                    // merged width and 1/rows of its height. Requiring
                    // a 1x1 grid span (the old check) false-failed
                    // every partial split, e.g. a 2x2 merged cell
                    // split 1x2, whose subcells still span 2 rows.
                    double expectedWidth = mergedWidth / columns;
                    double expectedHeight = mergedHeight / rows;
                    Verify(table.Rows.Count == gridRows &&
                        table.Columns.Count == gridColumns &&
                        Near(splitShape.Left, originLeft, 1.0) &&
                        Near(splitShape.Top, originTop, 1.0) &&
                        Near(splitShape.Width, expectedWidth,
                            Math.Max(1.0, expectedWidth * 0.01)) &&
                        Near(splitShape.Height, expectedHeight,
                            Math.Max(1.0, expectedHeight * 0.01)),
                        "Table split");
                    return true;
                }
                case "table.banding":
                {
                    var shape = RequireTable(Shape(pres, a));
                    var table = shape.Table;
                    // PIA 15 Table members are HorizBanding /
                    // FirstCol / LastCol (not HorzBanding /
                    // FirstColumn / LastColumn); the journal DTO
                    // field names keep their original spelling.
                    if (CapabilityArgs.Has(a, "horizontal"))
                        table.HorizBanding =
                            CapabilityArgs.B(a, "horizontal");
                    if (CapabilityArgs.Has(a, "vertical"))
                        table.VertBanding = CapabilityArgs.B(a, "vertical");
                    if (CapabilityArgs.Has(a, "firstRow"))
                        table.FirstRow = CapabilityArgs.B(a, "firstRow");
                    if (CapabilityArgs.Has(a, "lastRow"))
                        table.LastRow = CapabilityArgs.B(a, "lastRow");
                    if (CapabilityArgs.Has(a, "firstColumn"))
                        table.FirstCol =
                            CapabilityArgs.B(a, "firstColumn");
                    if (CapabilityArgs.Has(a, "lastColumn"))
                        table.LastCol = CapabilityArgs.B(a, "lastColumn");
                    Verify((!CapabilityArgs.Has(a, "horizontal") ||
                            table.HorizBanding ==
                                CapabilityArgs.B(a, "horizontal")) &&
                        (!CapabilityArgs.Has(a, "vertical") ||
                            table.VertBanding ==
                                CapabilityArgs.B(a, "vertical")) &&
                        (!CapabilityArgs.Has(a, "firstRow") ||
                            table.FirstRow ==
                                CapabilityArgs.B(a, "firstRow")) &&
                        (!CapabilityArgs.Has(a, "lastRow") ||
                            table.LastRow == CapabilityArgs.B(a, "lastRow")) &&
                        (!CapabilityArgs.Has(a, "firstColumn") ||
                            table.FirstCol ==
                                CapabilityArgs.B(a, "firstColumn")) &&
                        (!CapabilityArgs.Has(a, "lastColumn") ||
                            table.LastCol ==
                                CapabilityArgs.B(a, "lastColumn")),
                        "Table banding");
                    return true;
                }
                case "table.row_height":
                {
                    var shape = RequireTable(Shape(pres, a));
                    int row = CapabilityArgs.I(a, "row", 1, 1,
                        shape.Table.Rows.Count);
                    double height = CapabilityArgs.D(a, "height", 0, 1, 2000);
                    shape.Table.Rows[row].Height = (float)height;
                    // PowerPoint may grow a row to fit its text; a
                    // larger read-back is its layout decision, a
                    // smaller one means the write did not land.
                    Verify(shape.Table.Rows[row].Height >= height - 0.5,
                        "Table row height");
                    return true;
                }
                case "table.column_width":
                {
                    var shape = RequireTable(Shape(pres, a));
                    int column = CapabilityArgs.I(a, "column", 1, 1,
                        shape.Table.Columns.Count);
                    double width = CapabilityArgs.D(a, "width", 0, 1, 5000);
                    shape.Table.Columns[column].Width = (float)width;
                    Verify(Near(shape.Table.Columns[column].Width, width),
                        "Table column width");
                    return true;
                }
                case "chart.title":
                {
                    object chart = RequireChart(Shape(pres, a));
                    string title = TextArg(a, "title", "").Trim();
                    if (title.Length > 0)
                    {
                        ChartSet(chart, "HasTitle", true);
                        ChartSet(ChartGet(chart, "ChartTitle"), "Text", title);
                    }
                    else ChartSet(chart, "HasTitle", false);
                    bool hasTitle = Convert.ToBoolean(
                        ChartGet(chart, "HasTitle"),
                        CultureInfo.InvariantCulture);
                    Verify(hasTitle == (title.Length > 0) &&
                        (title.Length == 0 ||
                         PowerPointFidelity.SameText(Convert.ToString(
                            ChartGet(ChartGet(chart, "ChartTitle"), "Text"),
                            CultureInfo.InvariantCulture), title)),
                        "Chart title");
                    return true;
                }
                case "chart.legend":
                {
                    object chart = RequireChart(Shape(pres, a));
                    string position =
                        CapabilityArgs.S(a, "position", "").Trim();
                    bool visible = CapabilityArgs.Has(a, "visible")
                        ? CapabilityArgs.B(a, "visible")
                        : position.Length > 0;
                    ChartSet(chart, "HasLegend", visible);
                    if (visible && position.Length > 0)
                        ChartSet(ChartGet(chart, "Legend"), "Position",
                            PowerPointFidelity.LegendPositionValue(position));
                    bool hasLegend = Convert.ToBoolean(
                        ChartGet(chart, "HasLegend"),
                        CultureInfo.InvariantCulture);
                    Verify(hasLegend == visible &&
                        (!visible || position.Length == 0 ||
                         Convert.ToInt32(ChartGet(ChartGet(chart, "Legend"),
                             "Position"), CultureInfo.InvariantCulture) ==
                             PowerPointFidelity.LegendPositionValue(position)),
                        "Chart legend");
                    return true;
                }
                case "chart.type":
                {
                    object chart = RequireChart(Shape(pres, a));
                    int type = PowerPointFidelity.ChartTypeValue(
                        CapabilityArgs.S(a, "type", ""));
                    if (type == PowerPointFidelity.ChartTypeValue("pie"))
                    {
                        var series = ChartGet(chart, "SeriesCollection")
                            as Office.SeriesCollection;
                        int count = series == null ? -1 : series.Count;
                        if (count != 1)
                            throw new InvalidOperationException(
                                "A pie chart takes exactly one series; " +
                                "this chart has " + count + ".");
                    }
                    ChartSet(chart, "ChartType", type);
                    Verify(Convert.ToInt32(ChartGet(chart, "ChartType"),
                        CultureInfo.InvariantCulture) == type, "Chart type");
                    return true;
                }
                case "chart.data_labels":
                {
                    object chart = RequireChart(Shape(pres, a));
                    bool visible = CapabilityArgs.B(a, "visible", true);
                    var series = ChartGet(chart, "SeriesCollection")
                        as Office.SeriesCollection;
                    if (series == null || series.Count < 1)
                        throw new InvalidOperationException(
                            "Chart has no series.");
                    for (int i = 1; i <= series.Count; i++)
                        series.Item(i).HasDataLabels = visible;
                    for (int i = 1; i <= series.Count; i++)
                        Verify(series.Item(i).HasDataLabels == visible,
                            "Chart data labels");
                    return true;
                }
                case "notes.append":
                {
                    var slide = Slide(pres, a);
                    var notes = CapabilityArgs.NotesBodyShape(slide);
                    if (notes == null || notes.TextFrame == null)
                        throw new InvalidOperationException(
                            "Speaker-notes placeholder is unavailable on this slide.");
                    // Bound by Length before materializing the whole
                    // notes text: existing notes can be far past the cap.
                    string addition = TextArg(a, "text", "");
                    int existingLength = 0;
                    try
                    {
                        existingLength =
                            notes.TextFrame.TextRange.Length;
                    }
                    catch { }
                    if (existingLength + addition.Length + 1 > 20000)
                        throw new ArgumentException(
                            "Speaker notes would exceed 20000 characters.");
                    string before = notes.TextFrame.TextRange.Text ?? "";
                    string after = PowerPointFidelity.AppendNotesText(
                        before, addition);
                    if (after.Length > 20000)
                        throw new ArgumentException(
                            "Speaker notes would exceed 20000 characters.");
                    notes.TextFrame.TextRange.Text = after;
                    Verify(PowerPointFidelity.SameText(
                        notes.TextFrame.TextRange.Text, after),
                        "Speaker-notes append");
                    return true;
                }
                case "notes.direction":
                {
                    var slide = Slide(pres, a);
                    var notes = CapabilityArgs.NotesBodyShape(slide);
                    if (notes == null || notes.TextFrame == null)
                        throw new InvalidOperationException(
                            "Speaker-notes placeholder is unavailable on this slide.");
                    ApplyTextDirection(notes,
                        PowerPointFidelity.DirectionArg(a));
                    return true;
                }
                case "transition.apply_all":
                {
                    var effect = TransitionEffect(
                        CapabilityArgs.S(a, "type", "fade"));
                    float? seconds = CapabilityArgs.Has(a, "seconds")
                        ? (float?)CapabilityArgs.D(a, "seconds", 1, 0, 60)
                        : null;
                    foreach (Ppt.Slide slide in pres.Slides)
                    {
                        slide.SlideShowTransition.EntryEffect = effect;
                        if (seconds.HasValue)
                            slide.SlideShowTransition.Duration =
                                seconds.Value;
                    }
                    foreach (Ppt.Slide slide in pres.Slides)
                        Verify(slide.SlideShowTransition.EntryEffect ==
                                effect &&
                            (!seconds.HasValue || Near(
                                slide.SlideShowTransition.Duration,
                                seconds.Value, 0.05)),
                            "Transition apply-to-all");
                    return true;
                }
                case "animation.set":
                {
                    var slide = Slide(pres, a);
                    var shape = Shape(pres, a);
                    string triggerName =
                        PowerPointFidelity.ValidateAnimationTrigger(
                            CapabilityArgs.S(a, "trigger", "after"));
                    var trigger = triggerName == "click"
                        ? Ppt.MsoAnimTriggerType.msoAnimTriggerOnPageClick
                        : triggerName == "with"
                            ? Ppt.MsoAnimTriggerType.msoAnimTriggerWithPrevious
                            : Ppt.MsoAnimTriggerType.msoAnimTriggerAfterPrevious;
                    var sequence = slide.TimeLine.MainSequence;
                    int before = sequence.Count;
                    var added = sequence.AddEffect(shape,
                        AnimationEffect(CapabilityArgs.S(a, "effect", "")),
                        Ppt.MsoAnimateByLevel.msoAnimateLevelNone, trigger);
                    if (CapabilityArgs.Has(a, "seconds"))
                        added.Timing.Duration = (float)CapabilityArgs.D(
                            a, "seconds", 1, 0, 60);
                    Verify(sequence.Count == before + 1 &&
                        added.Timing.TriggerType == trigger &&
                        (!CapabilityArgs.Has(a, "seconds") || Near(added.Timing.Duration,
                            CapabilityArgs.D(a, "seconds", 1, 0, 60),
                            0.05)),
                        "Animation");
                    return true;
                }
                default:
                    return false;
            }
        }
    }
}
