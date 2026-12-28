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
                "slide,text,visible=true|false(optional, default: visible iff text non-empty)");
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
                "slide,shape,direction=rtl|ltr|auto (default auto)");
            Add(x, "table.merge_cells", "Tables",
                "Merge a rectangular block of table cells (at least two cells).",
                "slide,shape,startRow,startColumn,endRow,endColumn (all required)");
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
                "slide,shape,visible=true|false(optional, default true when position given),position=bottom|top|left|right(optional)");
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
                "slide,direction=rtl|ltr|auto (default auto)");
            Add(x, "transition.apply_all", "Transitions",
                "Apply one transition type and duration to EVERY slide in the presentation.",
                "type=none|fade|push|wipe|split|blinds|checkerboard|cover|dissolve,seconds(optional)");
            Add(x, "animation.set", "Animations",
                "Add one whitelisted animation effect to a shape with click/with/after trigger and duration.",
                "slide,shape,effect=fade|appear|fly|wipe|blinds|checkerboard|split|spin|growShrink|teeter,trigger=click|with|after(optional, default after),seconds(optional)");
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
                ? PowerPointFidelity.TruncateSafe(value, 120) + "…[+" + (value.Length - 120) + " chars]"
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
                        CapabilityArgs.RequiredText(a, "text"), "text");
                    if (!PowerPointFidelity.HasVisibleText(text))
                        text = "";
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
                        " only; its slides stay in the presentation. " +
                        "This cannot be journal-reverted. / " +
                        "فقط سربرگ بخش " + section +
                        " حذف می‌شود؛ اسلایدهای آن در ارائه می‌مانند. " +
                        "این کار با ژورنال برگشت‌پذیر نیست.";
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
                        SlideArg(a) +
                        ". This cannot be journal-reverted. / " +
                        shapes.Length +
                        " شکل در اسلاید " + SlideArg(a) +
                        " گروه می‌شوند. این کار با ژورنال برگشت‌پذیر نیست.";
                }
                case "shape.ungroup":
                    return "Ungroup shape '" + ShapeArg(a) + "' on slide " +
                        SlideArg(a) +
                        ". This cannot be journal-reverted. / گروه شکل «" +
                        ShapeArg(a) + "» در اسلاید " + SlideArg(a) +
                        " باز می‌شود. این کار با ژورنال برگشت‌پذیر نیست.";
                case "shape.alt_text":
                {
                    string alt = PowerPointFidelity.ValidatePlainText(
                        CapabilityArgs.RequiredText(a, "altText"),
                        "altText").Trim();
                    if (!PowerPointFidelity.HasVisibleText(alt))
                        alt = "";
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
                        "by PowerPoint. This cannot be journal-reverted. / سلول‌های جدول در اسلاید " +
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
                        " جدا می‌شود. This cannot be journal-reverted.";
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
                        CapabilityArgs.RequiredText(a, "title"),
                        "title").Trim();
                    if (!PowerPointFidelity.HasVisibleText(title))
                        title = "";
                    if (title.Length > 200)
                        throw new ArgumentException(
                            "title must be at most 200 characters.");
                    return (title.Length > 0
                        ? "Set chart '" + ShapeArg(a) + "' title on slide " +
                          SlideArg(a) + " to '" + Short(title) + "'."
                        : "Clear the title of chart '" + ShapeArg(a) +
                          "' on slide " + SlideArg(a) + ".") +
                        " / عنوان نمودار در اسلاید " + SlideArg(a) +
                        " («" + ShapeArg(a) + "»)" +
                        (title.Length > 0
                            ? " به «" + Short(title) + "» تنظیم می‌شود."
                            : " پاک می‌شود.");
                }
                case "chart.legend":
                {
                    if (!CapabilityArgs.Has(a, "visible") &&
                        CapabilityArgs.S(a, "position", "").Trim().Length == 0)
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
                        CapabilityArgs.RequiredText(a, "text"), "text");
                    // AppendNotesText rejects invisible-only text at
                    // apply; preview must reject it before confirmation.
                    if (!PowerPointFidelity.HasVisibleText(text) ||
                        text.Length > 10000)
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
                    if (CapabilityArgs.Has(a, "seconds") &&
                        CapabilityArgs.D(a, "seconds", 1, 0, 60) <= 0)
                        throw new ArgumentException(
                            "seconds must be greater than 0 (a zero-duration transition is no transition).");
                    return "Apply the " + type + " transition to EVERY " +
                        "slide in this presentation" +
                        (CapabilityArgs.Has(a, "seconds")
                            ? " (" + CapabilityArgs.S(a, "seconds", "") +
                              " seconds)" : "") +
                        ". This overwrites each slide's current " +
                        "transition. / گذار " + type +
                        " روی همه اسلایدهای این ارائه اعمال می‌شود و " +
                        "گذار فعلی هر اسلاید را بازنویسی می‌کند. " +
                        "This cannot be journal-reverted.";
                }
                case "animation.set":
                {
                    string effect = PowerPointFidelity.ValidateAnimationEffect(
                        CapabilityArgs.S(a, "effect", ""));
                    string trigger = PowerPointFidelity.ValidateAnimationTrigger(
                        CapabilityArgs.S(a, "trigger", "after"));
                    if (CapabilityArgs.Has(a, "seconds") &&
                        CapabilityArgs.D(a, "seconds", 1, 0, 60) <= 0)
                        throw new ArgumentException(
                            "seconds must be greater than 0 (a zero-duration animation never plays).");
                    return "Add the " + effect + " animation to shape '" +
                        ShapeArg(a) + "' on slide " + SlideArg(a) +
                        " (trigger: " + trigger + "). / انیمیشن " + effect +
                        " به شکل «" + ShapeArg(a) + "» در اسلاید " +
                        SlideArg(a) + " افزوده می‌شود. " +
                        "This cannot be journal-reverted.";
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

        /// <summary>Resolve a shape argument without guessing:
        /// a numeric entry is a one-based index UNLESS a shape is
        /// literally named that number at a different position
        /// (then the entry is ambiguous and refused, never silently
        /// the index), and a name matching several shapes is
        /// refused instead of first-match. Shared by every
        /// PowerPoint capability path.</summary>
        internal static Ppt.Shape ResolveShapeChecked(
            Ppt.Slide slide, string raw)
        {
            string entry = (raw ?? "").Trim();
            if (entry.Length == 0)
                throw new ArgumentException("Missing shape.");
            int index;
            bool numeric = PowerPointFidelity.TryShapeIndex(entry, out index);
            Ppt.Shape named = null;
            int namedCount = 0, namedPosition = 0;
            for (int i = 1; i <= slide.Shapes.Count; i++)
            {
                string name = null;
                try { name = slide.Shapes[i].Name; } catch { }
                if (string.Equals(name, entry,
                        StringComparison.OrdinalIgnoreCase))
                { named = slide.Shapes[i]; namedCount++; namedPosition = i; }
            }
            if (namedCount > 1)
                throw new InvalidOperationException(
                    "Shape name '" + entry + "' is ambiguous ("+namedCount+" shapes) on this slide; refusing an ambiguous " +
                    "write. Rename the target shape first.");
            if (numeric)
            {
                if (index >= 1 && index <= slide.Shapes.Count)
                {
                    if (namedCount > 0 && namedPosition != index)
                        throw new InvalidOperationException(
                            "Shape '" + entry + "' is ambiguous: index " +
                            index + " is '" + slide.Shapes[index].Name +
                            "' but a shape named '" + entry +
                            "' sits at position " + namedPosition +
                            ". Rename one shape or use its exact name.");
                    return slide.Shapes[index];
                }
                if (namedCount == 1) return named;
                throw new ArgumentException(
                    "shape index must be between 1 and " +
                    slide.Shapes.Count + ".");
            }
            if (namedCount == 0)
                throw new InvalidOperationException(
                    "Shape not found on this slide: " + entry);
            if (namedCount > 1)
                throw new InvalidOperationException(
                    "Shape name '" + entry + "' matches " + namedCount +
                    " shapes on this slide; refusing an ambiguous " +
                    "write. Rename the target shape first.");
            return named;
        }

        private static Ppt.Shape ResolveShape(Ppt.Slide slide, string raw)
        {
            return ResolveShapeChecked(slide, raw);
        }

        /// <summary>Refuse adding the same effect to the same
        /// shape twice: repeated animation.set/fade calls stacked
        /// duplicate effects the preview never mentioned.</summary>
        internal static void RequireNoDuplicateAnimation(
            Ppt.Slide slide, Ppt.Shape shape, Ppt.MsoAnimEffect effect)
        {
            var sequence = slide.TimeLine.MainSequence;
            for (int i = 1; i <= sequence.Count; i++)
            {
                try
                {
                    if (sequence[i].Shape != null &&
                        sequence[i].Shape.Id == shape.Id &&
                        sequence[i].EffectType == effect)
                        throw new InvalidOperationException(
                            "Shape '" + shape.Name + "' already has the " +
                            effect + " animation; refusing to stack a duplicate.");
                }
                catch (InvalidOperationException) { throw; }
                catch { /* unreadable effect: keep scanning */ }
            }
        }

        /// <summary>Live-target validation for preview and apply:
        /// the slide/section/shape must exist, resolve unambiguously
        /// and be of the type the capability needs, BEFORE the user
        /// confirms and before anything mutates. The pure
        /// DescribePreview(id,args) cannot see the presentation, so
        /// callers with one must use the overload below.</summary>
        private static void ValidateTarget(Ppt.Presentation pres,
            string id, JObject a)
        {
            switch (id)
            {
                case "transition.apply_all":
                    if (pres.Slides.Count < 1)
                        throw new InvalidOperationException(
                            "The presentation has no slides.");
                    return;
                case "section.rename":
                {
                    int section = CapabilityArgs.I(a, "section", 1, 1,
                        pres.SectionProperties.Count);
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    // Duplicate-name refusal lived only at apply:
                    // the user confirmed, then it failed. Refuse at
                    // preview like every other live-target check.
                    for (int i = 1; i <= pres.SectionProperties.Count; i++)
                        if (i != section && string.Equals(
                                pres.SectionProperties.Name(i), name,
                                StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "A section named '" + name +
                                "' already exists.");
                    return;
                }
                case "section.delete":
                    CapabilityArgs.I(a, "section", 1, 1,
                        pres.SectionProperties.Count);
                    return;
            }
            var slide = Slide(pres, a); // slide index within count
            switch (id)
            {
                case "slide.layout_by_name":
                {
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    int matches = 0;
                    var layouts = slide.Master.CustomLayouts;
                    for (int i = 1; i <= layouts.Count; i++)
                        if (string.Equals(layouts[i].Name, name,
                                StringComparison.OrdinalIgnoreCase))
                            matches++;
                    if (matches == 0)
                        throw new InvalidOperationException("Layout '" +
                            name + "' does not exist in this slide's master.");
                    if (matches > 1)
                        throw new InvalidOperationException("Layout name '" +
                            name + "' is ambiguous in this slide's master.");
                    return;
                }
                case "slide.follow_master_graphics":
                case "slide.footer":
                case "slide.slide_number":
                    return;
                case "notes.append":
                case "notes.direction":
                    if (CapabilityArgs.NotesBodyShape(slide) == null)
                        throw new InvalidOperationException(
                            "Speaker-notes placeholder is unavailable on this slide.");
                    return;
                case "shape.group":
                {
                    var seen = new HashSet<int>();
                    foreach (string entry in
                             PowerPointFidelity.ValidateGroupShapes(a))
                    {
                        var member = ResolveShape(slide, entry);
                        if (member.Type ==
                                Office.MsoShapeType.msoPlaceholder)
                            throw new InvalidOperationException(
                                "Placeholder shapes cannot be grouped ('" +
                                member.Name + "').");
                        if (!seen.Add(member.Id))
                            throw new ArgumentException(
                                "The same shape appears twice in shapes.");
                    }
                    return;
                }
            }
            var shape = ResolveShape(slide, ShapeArg(a));
            switch (id)
            {
                case "shape.ungroup":
                    if (shape.Type != Office.MsoShapeType.msoGroup)
                        throw new InvalidOperationException(
                            "Shape is not a group.");
                    break;
                case "picture.crop":
                    if (shape.Type != Office.MsoShapeType.msoPicture &&
                        shape.Type != Office.MsoShapeType.msoLinkedPicture)
                        throw new InvalidOperationException(
                            "Shape is not a picture.");
                    break;
                case "text.direction":
                    if (shape.HasTextFrame != Office.MsoTriState.msoTrue)
                        throw new InvalidOperationException(
                            "Shape has no text frame.");
                    break;
                case "table.merge_cells":
                case "table.split_cell":
                case "table.banding":
                case "table.row_height":
                case "table.column_width":
                {
                    var table = RequireTable(shape).Table;
                    if (id == "table.merge_cells")
                    {
                        int[] rect =
                            PowerPointFidelity.ValidateMergeRectangle(a);
                        if (rect[2] > table.Rows.Count ||
                            rect[3] > table.Columns.Count)
                            throw new ArgumentException(
                                "Merge rectangle exceeds the table (" +
                                table.Rows.Count + "x" +
                                table.Columns.Count + ").");
                    }
                    if (id == "table.split_cell")
                    {
                        CapabilityArgs.I(a, "row", 1, 1, table.Rows.Count);
                        CapabilityArgs.I(a, "column", 1, 1,
                            table.Columns.Count);
                    }
                    if (id == "table.row_height")
                        CapabilityArgs.I(a, "row", 1, 1, table.Rows.Count);
                    if (id == "table.column_width")
                        CapabilityArgs.I(a, "column", 1, 1,
                            table.Columns.Count);
                    break;
                }
                case "chart.title":
                case "chart.legend":
                case "chart.type":
                case "chart.data_labels":
                    RequireChart(shape);
                    break;
            }
        }

        /// <summary>Preview with live-target validation. The engine
        /// should call this overload (it has the presentation) so the
        /// user never confirms a write to a missing/ambiguous/wrong-
        /// type target that only fails at apply.</summary>
        public static string DescribePreview(Ppt.Presentation pres,
            string id, JObject a)
        {
            string preview = DescribePreview(id, a);
            if (preview == null || pres == null) return preview;
            ValidateTarget(pres, id, a ?? new JObject());
            if (id == "section.delete" || id == "section.rename")
            {
                // Name the actual section, not just its index: the
                // user must confirm WHICH header goes/renames.
                try
                {
                    var sections = pres.SectionProperties;
                    int section = CapabilityArgs.I(a, "section", 1, 1,
                        sections.Count);
                    object first = sections.GetType().InvokeMember(
                        "FirstSlide",
                        System.Reflection.BindingFlags.InvokeMethod,
                        null, sections, new object[] { section });
                    object count = sections.GetType().InvokeMember(
                        "SlidesCount",
                        System.Reflection.BindingFlags.InvokeMethod,
                        null, sections, new object[] { section });
                    preview += "\nSection: \"" + sections.Name(section) +
                        "\" (first slide " + first + ", " + count +
                        " slide(s)).";
                }
                catch { }
            }
            return preview;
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
            var oldAlignment =
                shape.TextFrame.TextRange.ParagraphFormat.Alignment;
            int oldDirection = ReadTextDirection(shape);
            try
            {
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
                // Unreadable (-1) is not success: alignment alone
                // left Persian text right-aligned but still
                // LTR-ordered, and the write reported done.
                Verify(read == (rtl ? 1 : 0), "Text direction");
            }
            catch
            {
                // Alignment without the direction (or vice versa) is a
                // half-applied RTL write: restore both.
                try
                {
                    shape.TextFrame.TextRange.ParagraphFormat.Alignment =
                        oldAlignment;
                    if (oldDirection >= 0)
                        shape.TextFrame2.TextRange.ParagraphFormat
                            .TextDirection = oldDirection == 1
                                ? Office.MsoTextDirection
                                    .msoTextDirectionRightToLeft
                                : Office.MsoTextDirection
                                    .msoTextDirectionLeftToRight;
                }
                catch { }
                throw;
            }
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

        /// <summary>Preview-time target validation: DescribePreview
        /// is pure argument checking, so a preview naming slide 99,
        /// a missing shape, section 9, an absent layout, a non-group
        /// ungroup target or a row past the real table was shown
        /// for confirmation and only failed at apply. Resolve the
        /// exact target (PowerPointFidelity.PreviewTargetKind)
        /// against the live deck before confirmation, mirroring
        /// the guards apply enforces.</summary>
        public static void ValidatePreviewTarget(
            Ppt.Presentation pres, string id, JObject a)
        {
            if (pres == null || id == null) return;
            a = a ?? new JObject();
            string kind = PowerPointFidelity.PreviewTargetKind(id);
            if (kind == "none") return;
            if (kind == "slide-add")
            {
                CapabilityArgs.I(a, "index", pres.Slides.Count + 1,
                    1, pres.Slides.Count + 1);
                return;
            }
            if (kind == "section")
            {
                int section = CapabilityArgs.I(a, "section", 1, 1,
                    10000);
                int sections = pres.SectionProperties.Count;
                if (section > sections)
                    throw new ArgumentException("section must be " +
                        "between 1 and " + sections + ".");
                return;
            }
            if (kind == "slide")
            {
                Slide(pres, a);
                if (id == "slide.move")
                    CapabilityArgs.I(a, "index", 1, 1,
                        pres.Slides.Count);
                if (id == "slide.layout")
                {
                    var layouts = Slide(pres, a).Master.CustomLayouts;
                    CapabilityArgs.I(a, "layoutIndex", 1, 1,
                        Math.Max(1, layouts.Count));
                }
                return;
            }
            if (kind == "layout")
            {
                var slide = Slide(pres, a);
                string name = PowerPointFidelity.ValidateBoundedName(
                    TextArg(a, "name", ""), "name", 255);
                var layouts = slide.Master.CustomLayouts;
                int matches = 0;
                for (int i = 1; i <= layouts.Count; i++)
                    if (string.Equals(layouts[i].Name, name,
                            StringComparison.OrdinalIgnoreCase))
                        matches++;
                if (matches == 0)
                    throw new InvalidOperationException("Layout '" +
                        name + "' does not exist in this slide's master.");
                if (matches > 1)
                    throw new InvalidOperationException("Layout name '" +
                        name + "' is ambiguous in this slide's master (" +
                        matches + " layouts); use slide.layout by index.");
                return;
            }
            if (kind == "notes")
            {
                var notes = CapabilityArgs.NotesBodyShape(
                    Slide(pres, a));
                if (notes == null || notes.TextFrame == null)
                    throw new InvalidOperationException(
                        "Speaker-notes placeholder is unavailable " +
                        "on this slide.");
                return;
            }
            if (kind == "group")
            {
                var slide = Slide(pres, a);
                foreach (string entry in
                         PowerPointFidelity.ValidateGroupShapes(a))
                {
                    var member = ResolveShape(slide, entry);
                    if (member.Type ==
                            Office.MsoShapeType.msoPlaceholder)
                        throw new InvalidOperationException(
                            "Placeholder shapes cannot be grouped ('" +
                            entry + "').");
                }
                return;
            }
            // kind == "shape"
            bool table = id.StartsWith("table.",
                StringComparison.Ordinal) && id != "table.add";
            bool chart = id.StartsWith("chart.",
                StringComparison.Ordinal);
            var previewShape = Shape(pres, a);
            if (id == "shape.ungroup" &&
                previewShape.Type != Office.MsoShapeType.msoGroup)
                throw new InvalidOperationException(
                    "Shape is not a group.");
            if (id == "picture.crop" &&
                previewShape.Type != Office.MsoShapeType.msoPicture &&
                previewShape.Type != Office.MsoShapeType.msoLinkedPicture)
                throw new InvalidOperationException(
                    "Shape is not a picture.");
            if ((id == "shape.text" || id == "text.direction" ||
                 id.StartsWith("text.", StringComparison.Ordinal)) &&
                previewShape.HasTextFrame != Office.MsoTriState.msoTrue)
                throw new InvalidOperationException(
                    "Shape has no text frame.");
            if (!table && !chart) return;
            if (table)
            {
                var tbl = RequireTable(previewShape).Table;
                int rows = tbl.Rows.Count, columns = tbl.Columns.Count;
                Action<int, int, string> cell = (r, c, what) =>
                {
                    if (r < 1 || r > rows || c < 1 || c > columns)
                        throw new ArgumentException(what + " R" + r +
                            "C" + c + " is outside the table (" +
                            rows + "x" + columns + ") on slide " +
                            SlideArg(a) + ".");
                };
                switch (id)
                {
                    case "table.merge_cells":
                        int[] rect = PowerPointFidelity
                            .ValidateMergeRectangle(a);
                        cell(rect[0], rect[1], "Merge start");
                        cell(rect[2], rect[3], "Merge end");
                        break;
                    case "table.split_cell":
                        cell(CapabilityArgs.I(a, "row", 1, 1, 75),
                             CapabilityArgs.I(a, "column", 1, 1, 75),
                             "Split cell");
                        break;
                    case "table.row_height":
                        cell(CapabilityArgs.I(a, "row", 1, 1, 75), 1,
                             "Row");
                        break;
                    case "table.column_width":
                        cell(1, CapabilityArgs.I(a, "column", 1, 1, 75),
                             "Column");
                        break;
                    case "table.cell_text":
                    case "table.cell_shading":
                    case "table.cell_alignment":
                        cell(CapabilityArgs.I(a, "row", 1, 1, 10000),
                             CapabilityArgs.I(a, "column", 1, 1, 10000),
                             "Cell");
                        break;
                }
            }
            else
            {
                object chartObject = RequireChart(previewShape);
                if (id == "chart.data_labels")
                {
                    var series = ChartGet(chartObject,
                        "SeriesCollection") as Office.SeriesCollection;
                    if (series == null || series.Count < 1)
                        throw new InvalidOperationException(
                            "Chart has no series.");
                }
            }
        }

        public static bool TryApplyPowerPoint(Ppt.Application app,
                                              string id, JObject a)
        {
            var activePres = CapabilityArgs.ActivePresentation(app);
            if (activePres == null)
                throw new InvalidOperationException("No active presentation.");
            // Re-validate exactly what the preview validated, so a stale
            // or hand-built arguments payload cannot bypass the whitelist.
            if (DescribePreview(id, a) == null) return false;
            ValidateTarget(activePres, id, a);

            switch (id)
            {
                case "slide.layout_by_name":
                {
                    var targetSlide = Slide(activePres, a);
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    var layouts = targetSlide.Master.CustomLayouts;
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
                    var oldLayout = targetSlide.CustomLayout;
                    try
                    {
                        targetSlide.CustomLayout = match;
                        Verify(string.Equals(targetSlide.CustomLayout.Name,
                            match.Name, StringComparison.Ordinal), "Layout");
                    }
                    catch
                    {
                        try { targetSlide.CustomLayout = oldLayout; } catch { }
                        throw;
                    }
                    return true;
                }
                case "slide.follow_master_graphics":
                {
                    var targetSlide = Slide(activePres, a);
                    bool enabled = CapabilityArgs.B(a, "enabled", true);
                    var oldDisplay = targetSlide.DisplayMasterShapes;
                    try
                    {
                        targetSlide.DisplayMasterShapes = enabled
                            ? Office.MsoTriState.msoTrue
                            : Office.MsoTriState.msoFalse;
                        Verify((targetSlide.DisplayMasterShapes ==
                                Office.MsoTriState.msoTrue) == enabled,
                            "Master graphics");
                    }
                    catch
                    {
                        try { targetSlide.DisplayMasterShapes = oldDisplay; }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "slide.footer":
                {
                    var targetSlide = Slide(activePres, a);
                    string text = CapabilityArgs.RequiredText(a, "text");
                    if (!PowerPointFidelity.HasVisibleText(text))
                        text = "";
                    bool visible = CapabilityArgs.Has(a, "visible")
                        ? CapabilityArgs.B(a, "visible") : text.Length > 0;
                    var footer = targetSlide.HeadersFooters.Footer;
                    string oldText = footer.Text ?? "";
                    var oldVisible = footer.Visible;
                    try
                    {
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
                    }
                    catch
                    {
                        try { footer.Text = oldText; footer.Visible = oldVisible; } catch { }
                        throw;
                    }
                    return true;
                }
                case "slide.slide_number":
                {
                    var targetSlide = Slide(activePres, a);
                    bool visible = CapabilityArgs.B(a, "visible", true);
                    var number = targetSlide.HeadersFooters.SlideNumber;
                    var oldVisible = number.Visible;
                    try
                    {
                        number.Visible = visible
                            ? Office.MsoTriState.msoTrue
                            : Office.MsoTriState.msoFalse;
                        Verify((number.Visible ==
                                Office.MsoTriState.msoTrue) == visible,
                            "Slide number");
                    }
                    catch
                    {
                        try { number.Visible = oldVisible; } catch { }
                        throw;
                    }
                    return true;
                }
                case "section.rename":
                {
                    var sections = activePres.SectionProperties;
                    int section = CapabilityArgs.I(a, "section", 1, 1,
                        sections.Count);
                    string name = PowerPointFidelity.ValidateBoundedName(
                        TextArg(a, "name", ""), "name", 255);
                    for (int i = 1; i <= sections.Count; i++)
                        if (i != section && string.Equals(sections.Name(i),
                                name, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(
                                "A section named '" + name + "' already exists.");
                    string oldName = sections.Name(section);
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
                    try
                    {
                        Verify(string.Equals(sections.Name(section), name,
                            StringComparison.Ordinal), "Section rename");
                    }
                    catch
                    {
                        try
                        {
                            sections.GetType().InvokeMember("Rename",
                                System.Reflection.BindingFlags.InvokeMethod,
                                null, sections,
                                new object[] { section, oldName });
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "section.delete":
                {
                    var sections = activePres.SectionProperties;
                    int section = CapabilityArgs.I(a, "section", 1, 1,
                        sections.Count);
                    int beforeSections = sections.Count;
                    int beforeSlides = activePres.Slides.Count;
                    string oldSectionName = null;
                    int oldFirstSlide = 0;
                    try
                    {
                        oldSectionName = sections.Name(section);
                        oldFirstSlide = sections.FirstSlide(section);
                    }
                    catch { }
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
                    try
                    {
                        Verify(sections.Count == beforeSections - 1 &&
                            activePres.Slides.Count == beforeSlides,
                            "Section delete");
                    }
                    catch
                    {
                        // Rollback: re-create the header at its first
                        // targetSlide with its old name (slides never moved).
                        try
                        {
                            if (sections.Count == beforeSections - 1 &&
                                oldFirstSlide >= 1)
                            {
                                int restored = Convert.ToInt32(
                                    sections.GetType().InvokeMember(
                                        "AddBeforeSlide",
                                        System.Reflection.BindingFlags
                                            .InvokeMethod, null, sections,
                                        new object[] { oldFirstSlide }));
                                if (!string.IsNullOrEmpty(oldSectionName))
                                    sections.GetType().InvokeMember(
                                        "Rename",
                                        System.Reflection.BindingFlags
                                            .InvokeMethod, null, sections,
                                        new object[] { restored,
                                            oldSectionName });
                            }
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "shape.group":
                {
                    var targetSlide = Slide(activePres, a);
                    string[] entries =
                        PowerPointFidelity.ValidateGroupShapes(a);
                    var indices = new object[entries.Length];
                    var seenIds = new HashSet<int>();
                    for (int i = 0; i < entries.Length; i++)
                    {
                        var member = ResolveShape(targetSlide, entries[i]);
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
                    string name = TextArg(a, "name", "").Trim();
                    if (name.Length > 0)
                        for (int i = 1; i <= targetSlide.Shapes.Count; i++)
                            if (string.Equals(targetSlide.Shapes[i].Name, name,
                                    StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException(
                                    "A shape named '" + name +
                                    "' already exists on this slide; " +
                                    "grouping would silently uniquify it.");
                    int before = targetSlide.Shapes.Count;
                    var group = targetSlide.Shapes.Range(indices).Group();
                    try
                    {
                        if (name.Length > 0) group.Name = name;
                        try { group.Select(); } catch { }
                        Verify(group.Type == Office.MsoShapeType.msoGroup &&
                            group.GroupItems.Count == entries.Length &&
                            targetSlide.Shapes.Count == before - entries.Length + 1 &&
                            // A duplicate name is silently uniquified by
                            // PowerPoint; the requested name must land.
                            (name.Length == 0 || string.Equals(group.Name,
                                name, StringComparison.Ordinal)),
                            "Group");
                    }
                    catch
                    {
                        // A failed group must not leave the shapes
                        // grouped under a name nobody approved.
                        try { group.Ungroup(); } catch { }
                        throw;
                    }
                    return true;
                }
                case "shape.ungroup":
                {
                    var targetSlide = Slide(activePres, a);
                    var targetShape = Shape(activePres, a);
                    if (targetShape.Type != Office.MsoShapeType.msoGroup)
                        throw new InvalidOperationException(
                            "Shape is not a group.");
                    int members = targetShape.GroupItems.Count;
                    int before = targetSlide.Shapes.Count;
                    string oldName = targetShape.Name;
                    var range = targetShape.Ungroup();
                    try
                    {
                        Verify(range.Count == members &&
                            targetSlide.Shapes.Count == before - 1 + members,
                            "Ungroup");
                    }
                    catch
                    {
                        try
                        {
                            var regrouped = range.Group();
                            if (!string.IsNullOrEmpty(oldName)) regrouped.Name = oldName;
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "shape.alt_text":
                {
                    var targetShape = Shape(activePres, a);
                    string alt = CapabilityArgs.RequiredText(a, "altText").Trim();
                    if (!PowerPointFidelity.HasVisibleText(alt))
                        alt = "";
                    string oldAlt = targetShape.AlternativeText ?? "";
                    try
                    {
                        targetShape.AlternativeText = alt;
                        Verify(PowerPointFidelity.SameText(
                            targetShape.AlternativeText ?? "", alt),
                            "Alternative text");
                    }
                    catch
                    {
                        try { targetShape.AlternativeText = oldAlt; } catch { }
                        throw;
                    }
                    return true;
                }
                case "picture.crop":
                {
                    var targetShape = Shape(activePres, a);
                    if (targetShape.Type != Office.MsoShapeType.msoPicture &&
                        targetShape.Type != Office.MsoShapeType.msoLinkedPicture)
                        throw new InvalidOperationException(
                            "Shape is not a picture.");
                    var format = targetShape.PictureFormat;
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
                    // Crop values are points relative to the
                    // ORIGINAL picture size, not the displayed
                    // shape size: comparing against shape.Width
                    // mixed scales (a 200% picture passed crops
                    // removing the whole original; a 50% picture
                    // was refused valid crops). Probe the
                    // original size on a throwaway duplicate
                    // (Microsoft's documented route: clear its
                    // crops, ScaleWidth/Height(1, relative to
                    // original), read, delete). Probe failure
                    // fails closed before any crop write.
                    double originalWidth = 0, originalHeight = 0;
                    Ppt.Shape probe = null;
                    try
                    {
                        probe = targetShape.Duplicate()[1];
                        probe.PictureFormat.CropLeft = 0;
                        probe.PictureFormat.CropRight = 0;
                        probe.PictureFormat.CropTop = 0;
                        probe.PictureFormat.CropBottom = 0;
                        probe.ScaleWidth(1, Office.MsoTriState.msoTrue);
                        probe.ScaleHeight(1, Office.MsoTriState.msoTrue);
                        originalWidth = probe.Width;
                        originalHeight = probe.Height;
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            "Could not measure the picture's original " +
                            "size, so the crop was not applied: " +
                            ex.Message);
                    }
                    finally
                    {
                        if (probe != null)
                            try { probe.Delete(); } catch { }
                    }
                    if (PowerPointFidelity.CropRemovesWholePicture(
                            left, right, top, bottom,
                            originalWidth, originalHeight))
                        throw new ArgumentException(
                            "Crop would remove the whole picture.");
                    float oldLeft = format.CropLeft, oldRight = format.CropRight,
                        oldTop = format.CropTop, oldBottom = format.CropBottom;
                    try
                    {
                        // Write decreasing sides first: moving crop
                        // right->left (CropRight=90, new left=90,
                        // right=0) passes the final-state guard but
                        // the intermediate 90+90 state can clamp or
                        // throw mid-apply, leaving a partial crop.
                        var cropWrites = new List<Tuple<double, double,
                        Action<float>>>();
                        if (CapabilityArgs.Has(a, "left"))
                        cropWrites.Add(Tuple.Create(
                        (double)format.CropLeft, left,
                        (Action<float>)(v =>
                        format.CropLeft = v)));
                        if (CapabilityArgs.Has(a, "right"))
                        cropWrites.Add(Tuple.Create(
                        (double)format.CropRight, right,
                        (Action<float>)(v =>
                        format.CropRight = v)));
                        if (CapabilityArgs.Has(a, "top"))
                        cropWrites.Add(Tuple.Create(
                        (double)format.CropTop, top,
                        (Action<float>)(v =>
                        format.CropTop = v)));
                        if (CapabilityArgs.Has(a, "bottom"))
                        cropWrites.Add(Tuple.Create(
                        (double)format.CropBottom, bottom,
                        (Action<float>)(v =>
                        format.CropBottom = v)));
                        foreach (var write in cropWrites
                        .OrderBy(w => w.Item2 < w.Item1 ? 0 : 1))
                        write.Item3((float)write.Item2);
                        Verify(Near(format.CropLeft, left) &&
                        Near(format.CropRight, right) &&
                        Near(format.CropTop, top) &&
                        Near(format.CropBottom, bottom), "Picture crop");
                    }
                    catch
                    {
                        try
                        {
                            format.CropLeft = oldLeft; format.CropRight = oldRight;
                            format.CropTop = oldTop; format.CropBottom = oldBottom;
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "text.direction":
                    ApplyTextDirection(Shape(activePres, a),
                        PowerPointFidelity.DirectionArg(a));
                    return true;
                case "table.merge_cells":
                {
                    var targetShape = RequireTable(Shape(activePres, a));
                    int[] rect =
                        PowerPointFidelity.ValidateMergeRectangle(a);
                    var table = targetShape.Table;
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
                    int spanRows = rect[2] - rect[0] + 1;
                    int spanColumns = rect[3] - rect[1] + 1;
                    cell.Merge(table.Cell(rect[2], rect[3]));
                    // No Cell.MergeWidth/MergeHeight exists (see
                    // TryCellSpan): verify the merged cell's Shape
                    // now covers exactly the rectangle's grid size,
                    // at the same origin, with the grid unchanged.
                    var mergedShape = table.Cell(rect[0], rect[1]).Shape;
                    try
                    {
                        Verify(table.Rows.Count == gridRows &&
                            table.Columns.Count == gridColumns &&
                            Near(mergedShape.Left, originLeft, 1.0) &&
                            Near(mergedShape.Top, originTop, 1.0) &&
                            Near(mergedShape.Width, expectedWidth,
                                Math.Max(1.0, expectedWidth * 0.01)) &&
                            Near(mergedShape.Height, expectedHeight,
                                Math.Max(1.0, expectedHeight * 0.01)),
                            "Table merge");
                    }
                    catch
                    {
                        // Inverse of the merge just performed.
                        try
                        {
                            table.Cell(rect[0], rect[1])
                                .Split(spanRows, spanColumns);
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "table.split_cell":
                {
                    var targetShape = RequireTable(Shape(activePres, a));
                    var table = targetShape.Table;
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
                    try
                    {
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
                    }
                    catch
                    {
                        // Inverse of the split: merge the rectangle
                        // the subcells came from.
                        try
                        {
                            table.Cell(row, column).Merge(table.Cell(
                                row + rows - 1, column + columns - 1));
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "table.banding":
                {
                    var targetShape = RequireTable(Shape(activePres, a));
                    var table = targetShape.Table;
                    // PIA 15 Table members are HorizBanding /
                    // FirstCol / LastCol (not HorzBanding /
                    // FirstColumn / LastColumn); the journal DTO
                    // field names keep their original spelling.
                    // Parse every flag before mutating any, snapshot,
                    // and roll back on verify failure: a later invalid
                    // flag must not leave earlier flags applied.
                    bool? horizontal = CapabilityArgs.Has(a, "horizontal") ? (bool?)CapabilityArgs.B(a, "horizontal") : null;
                    bool? vertical = CapabilityArgs.Has(a, "vertical") ? (bool?)CapabilityArgs.B(a, "vertical") : null;
                    bool? firstRow = CapabilityArgs.Has(a, "firstRow") ? (bool?)CapabilityArgs.B(a, "firstRow") : null;
                    bool? lastRow = CapabilityArgs.Has(a, "lastRow") ? (bool?)CapabilityArgs.B(a, "lastRow") : null;
                    bool? firstColumn = CapabilityArgs.Has(a, "firstColumn") ? (bool?)CapabilityArgs.B(a, "firstColumn") : null;
                    bool? lastColumn = CapabilityArgs.Has(a, "lastColumn") ? (bool?)CapabilityArgs.B(a, "lastColumn") : null;
                    bool oldH = table.HorizBanding, oldV = table.VertBanding,
                        oldFr = table.FirstRow, oldLr = table.LastRow,
                        oldFc = table.FirstCol, oldLc = table.LastCol;
                    try
                    {
                        if (horizontal.HasValue) table.HorizBanding = horizontal.Value;
                        if (vertical.HasValue) table.VertBanding = vertical.Value;
                        if (firstRow.HasValue) table.FirstRow = firstRow.Value;
                        if (lastRow.HasValue) table.LastRow = lastRow.Value;
                        if (firstColumn.HasValue) table.FirstCol = firstColumn.Value;
                        if (lastColumn.HasValue) table.LastCol = lastColumn.Value;
                        Verify((!horizontal.HasValue || table.HorizBanding == horizontal.Value) &&
                            (!vertical.HasValue || table.VertBanding == vertical.Value) &&
                            (!firstRow.HasValue || table.FirstRow == firstRow.Value) &&
                            (!lastRow.HasValue || table.LastRow == lastRow.Value) &&
                            (!firstColumn.HasValue || table.FirstCol == firstColumn.Value) &&
                            (!lastColumn.HasValue || table.LastCol == lastColumn.Value),
                            "Table banding");
                    }
                    catch
                    {
                        try
                        {
                            table.HorizBanding = oldH; table.VertBanding = oldV;
                            table.FirstRow = oldFr; table.LastRow = oldLr;
                            table.FirstCol = oldFc; table.LastCol = oldLc;
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "table.row_height":
                {
                    var targetShape = RequireTable(Shape(activePres, a));
                    int row = CapabilityArgs.I(a, "row", 1, 1,
                        targetShape.Table.Rows.Count);
                    double height = CapabilityArgs.D(a, "height", 0, 1, 2000);
                    var heightsBefore = new float[targetShape.Table.Rows.Count + 1];
                    for (int i = 1; i <= targetShape.Table.Rows.Count; i++)
                        heightsBefore[i] = targetShape.Table.Rows[i].Height;
                    float beforeHeight = heightsBefore[row];
                    targetShape.Table.Rows[row].Height = (float)height;
                    // Exact read-back: PowerPoint growing the row
                    // past the request (text minimum) is NOT the
                    // requested height, and reporting success hid
                    // it. Restore and fail honestly instead.
                    if (!Near(targetShape.Table.Rows[row].Height, height,
                            Math.Max(0.5, height * 0.01)))
                    {
                        double landed = targetShape.Table.Rows[row].Height;
                        for (int i = 1; i < heightsBefore.Length; i++)
                            try { targetShape.Table.Rows[i].Height = heightsBefore[i]; }
                            catch { }
                        throw new InvalidOperationException(
                            "Table row height read-back verification " +
                            "failed: requested " + height +
                            "pt, PowerPoint stored " + landed +
                            "pt (cell content may force a taller row); " +
                            "the previous height was restored.");
                    }
                    return true;
                }
                case "table.column_width":
                {
                    var targetShape = RequireTable(Shape(activePres, a));
                    int column = CapabilityArgs.I(a, "column", 1, 1,
                        targetShape.Table.Columns.Count);
                    double width = CapabilityArgs.D(a, "width", 0, 1, 5000);
                    var widthsBefore = new float[targetShape.Table.Columns.Count + 1];
                    for (int i = 1; i <= targetShape.Table.Columns.Count; i++)
                        widthsBefore[i] = targetShape.Table.Columns[i].Width;
                    targetShape.Table.Columns[column].Width = (float)width;
                    // PowerPoint can redistribute the other columns
                    // to keep the table width: verify they did not
                    // move, not only the target column.
                    bool landedOk = Near(
                        targetShape.Table.Columns[column].Width, width);
                    for (int i = 1; i <= targetShape.Table.Columns.Count && landedOk; i++)
                        if (i != column &&
                            !Near(targetShape.Table.Columns[i].Width, widthsBefore[i]))
                            landedOk = false;
                    if (!landedOk)
                    {
                        try
                        {
                            for (int i = 1; i <= targetShape.Table.Columns.Count; i++)
                                targetShape.Table.Columns[i].Width = widthsBefore[i];
                        }
                        catch { }
                        throw new InvalidOperationException(
                            "Table column width read-back verification " +
                            "failed (PowerPoint redistributed column " +
                            "widths); previous widths were restored.");
                    }
                    return true;
                }
                case "chart.title":
                {
                    object chart = RequireChart(Shape(activePres, a));
                    string title = CapabilityArgs.RequiredText(a, "title").Trim();
                    if (!PowerPointFidelity.HasVisibleText(title))
                        title = "";
                    bool oldHasTitle = Convert.ToBoolean(
                        ChartGet(chart, "HasTitle"),
                        CultureInfo.InvariantCulture);
                    string oldTitle = "";
                    if (oldHasTitle)
                        try
                        {
                            oldTitle = Convert.ToString(
                                ChartGet(ChartGet(chart, "ChartTitle"),
                                    "Text"),
                                CultureInfo.InvariantCulture) ?? "";
                        }
                        catch { }
                    try
                    {
                        if (title.Length > 0)
                        {
                            ChartSet(chart, "HasTitle", true);
                            ChartSet(ChartGet(chart, "ChartTitle"),
                                "Text", title);
                        }
                        else ChartSet(chart, "HasTitle", false);
                        bool hasTitle = Convert.ToBoolean(
                            ChartGet(chart, "HasTitle"),
                            CultureInfo.InvariantCulture);
                        Verify(hasTitle == (title.Length > 0) &&
                            (title.Length == 0 ||
                             PowerPointFidelity.SameText(Convert.ToString(
                                ChartGet(ChartGet(chart, "ChartTitle"),
                                    "Text"),
                                CultureInfo.InvariantCulture), title)),
                            "Chart title");
                    }
                    catch
                    {
                        try
                        {
                            ChartSet(chart, "HasTitle", oldHasTitle);
                            if (oldHasTitle)
                                ChartSet(ChartGet(chart, "ChartTitle"),
                                    "Text", oldTitle);
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "chart.legend":
                {
                    object chart = RequireChart(Shape(activePres, a));
                    string position =
                        CapabilityArgs.S(a, "position", "").Trim();
                    bool visible = CapabilityArgs.Has(a, "visible")
                        ? CapabilityArgs.B(a, "visible")
                        : position.Length > 0;
                    // Validate the position BEFORE mutating: an
                    // invalid position used to throw after
                    // HasLegend had already flipped.
                    int? positionValue = position.Length > 0
                        ? (int?)PowerPointFidelity.LegendPositionValue(position)
                        : null;
                    bool oldHasLegend = Convert.ToBoolean(
                        ChartGet(chart, "HasLegend"),
                        CultureInfo.InvariantCulture);
                    int? oldPosition = null;
                    try
                    {
                        if (oldHasLegend)
                            oldPosition = Convert.ToInt32(
                                ChartGet(ChartGet(chart, "Legend"), "Position"),
                                CultureInfo.InvariantCulture);
                    }
                    catch { }
                    try
                    {
                    ChartSet(chart, "HasLegend", visible);
                    if (visible && positionValue.HasValue)
                        ChartSet(ChartGet(chart, "Legend"), "Position",
                            positionValue.Value);
                    bool hasLegend = Convert.ToBoolean(
                        ChartGet(chart, "HasLegend"),
                        CultureInfo.InvariantCulture);
                    Verify(hasLegend == visible &&
                        (!visible || !positionValue.HasValue ||
                         Convert.ToInt32(ChartGet(ChartGet(chart, "Legend"),
                             "Position"), CultureInfo.InvariantCulture) ==
                             positionValue.Value),
                        "Chart legend");
                    }
                    catch
                    {
                        try
                        {
                            ChartSet(chart, "HasLegend", oldHasLegend);
                            if (oldHasLegend && oldPosition.HasValue)
                                ChartSet(ChartGet(chart, "Legend"),
                                    "Position", oldPosition.Value);
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "chart.type":
                {
                    object chart = RequireChart(Shape(activePres, a));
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
                    int oldType = Convert.ToInt32(
                        ChartGet(chart, "ChartType"),
                        CultureInfo.InvariantCulture);
                    try
                    {
                        ChartSet(chart, "ChartType", type);
                        Verify(Convert.ToInt32(ChartGet(chart, "ChartType"),
                            CultureInfo.InvariantCulture) == type,
                            "Chart type");
                    }
                    catch
                    {
                        try { ChartSet(chart, "ChartType", oldType); }
                        catch { }
                        throw;
                    }
                    return true;
                }
                case "chart.data_labels":
                {
                    object chart = RequireChart(Shape(activePres, a));
                    bool visible = CapabilityArgs.B(a, "visible", true);
                    var series = ChartGet(chart, "SeriesCollection")
                        as Office.SeriesCollection;
                    if (series == null || series.Count < 1)
                        throw new InvalidOperationException(
                            "Chart has no series.");
                    var oldLabels = new bool[series.Count + 1];
                    for (int i = 1; i <= series.Count; i++)
                        oldLabels[i] = series.Item(i).HasDataLabels;
                    int changedLabels = 0;
                    try
                    {
                        for (int i = 1; i <= series.Count; i++)
                        {
                            series.Item(i).HasDataLabels = visible;
                            changedLabels = i;
                        }
                        for (int i = 1; i <= series.Count; i++)
                            Verify(series.Item(i).HasDataLabels == visible,
                                "Chart data labels");
                    }
                    catch (Exception ex)
                    {
                        bool rolledBack = true;
                        for (int i = 1; i <= series.Count; i++)
                            try { series.Item(i).HasDataLabels = oldLabels[i]; }
                            catch { rolledBack = false; }
                        throw new InvalidOperationException(
                            "Chart data labels failed after " +
                            changedLabels + " of " + series.Count +
                            " series (" + ex.Message + "); " +
                            (rolledBack
                                ? "changed series were rolled back."
                                : "rollback also failed — some series may be partially changed; inspect the chart before retrying."),
                            ex);
                    }
                    return true;
                }
                case "notes.append":
                {
                    var targetSlide = Slide(activePres, a);
                    var notes = CapabilityArgs.NotesBodyShape(targetSlide);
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
                    try
                    {
                        notes.TextFrame.TextRange.Text = after;
                        PowerPointHostAdapter.ApplyScriptTextDesign(
                            notes, after);
                        Verify(PowerPointFidelity.SameText(
                            notes.TextFrame.TextRange.Text, after),
                            "Speaker-notes append");
                    }
                    catch
                    {
                        try { notes.TextFrame.TextRange.Text = before; } catch { }
                        throw;
                    }
                    return true;
                }
                case "notes.direction":
                {
                    var targetSlide = Slide(activePres, a);
                    var notes = CapabilityArgs.NotesBodyShape(targetSlide);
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
                    if (seconds.HasValue && seconds.Value <= 0)
                        throw new ArgumentException(
                            "seconds must be greater than 0.");
                    var oldTransitions =
                        new List<KeyValuePair<Ppt.PpEntryEffect, float>>();
                    foreach (Ppt.Slide targetSlide in activePres.Slides)
                        oldTransitions.Add(
                            new KeyValuePair<Ppt.PpEntryEffect, float>(
                                targetSlide.SlideShowTransition.EntryEffect,
                                targetSlide.SlideShowTransition.Duration));
                    int touchedSlides = 0;
                    try
                    {
                        foreach (Ppt.Slide targetSlide in activePres.Slides)
                        {
                            // Count the slide as touched BEFORE its
                            // first write: a Duration throw after
                            // EntryEffect landed must not leave it
                            // outside the reported rollback set
                            // (rollback itself restores every slide).
                            touchedSlides++;
                            targetSlide.SlideShowTransition.EntryEffect = effect;
                            if (seconds.HasValue)
                                targetSlide.SlideShowTransition.Duration =
                                    seconds.Value;
                        }
                        foreach (Ppt.Slide targetSlide in activePres.Slides)
                            Verify(targetSlide.SlideShowTransition.EntryEffect ==
                                    effect &&
                                (!seconds.HasValue || Near(
                                    targetSlide.SlideShowTransition.Duration,
                                    seconds.Value, 0.05)),
                                "Transition apply-to-all");
                    }
                    catch (Exception ex)
                    {
                        // Every targetSlide's previous transition comes
                        // back: a verify failure on targetSlide 9 must not
                        // leave slides 1-8 rewritten.
                        bool rolledBack = true;
                        int i = 0;
                        foreach (Ppt.Slide targetSlide in activePres.Slides)
                        {
                            try
                            {
                                targetSlide.SlideShowTransition.EntryEffect =
                                    oldTransitions[i].Key;
                                targetSlide.SlideShowTransition.Duration =
                                    oldTransitions[i].Value;
                            }
                            catch { rolledBack = false; }
                            i++;
                        }
                        throw new InvalidOperationException(
                            "Transition apply-to-all failed after " +
                            touchedSlides + " of " +
                            oldTransitions.Count + " slides (" +
                            ex.Message + "); " +
                            (rolledBack
                                ? "changed slides were rolled back."
                                : "rollback also failed — some slides may keep the new transition; inspect before retrying."),
                            ex);
                    }
                    return true;
                }
                case "animation.set":
                {
                    var targetSlide = Slide(activePres, a);
                    var targetShape = Shape(activePres, a);
                    string triggerName =
                        PowerPointFidelity.ValidateAnimationTrigger(
                            CapabilityArgs.S(a, "trigger", "after"));
                    var trigger = triggerName == "click"
                        ? Ppt.MsoAnimTriggerType.msoAnimTriggerOnPageClick
                        : triggerName == "with"
                            ? Ppt.MsoAnimTriggerType.msoAnimTriggerWithPrevious
                            : Ppt.MsoAnimTriggerType.msoAnimTriggerAfterPrevious;
                    var effect = AnimationEffect(
                        CapabilityArgs.S(a, "effect", ""));
                    float? seconds = CapabilityArgs.Has(a, "seconds")
                        ? (float?)CapabilityArgs.D(a, "seconds", 1, 0, 60)
                        : null;
                    if (seconds.HasValue && seconds.Value <= 0)
                        throw new ArgumentException(
                            "seconds must be greater than 0.");
                    RequireNoDuplicateAnimation(targetSlide, targetShape, effect);
                    var sequence = targetSlide.TimeLine.MainSequence;
                    int before = sequence.Count;
                    var added = sequence.AddEffect(targetShape, effect,
                        Ppt.MsoAnimateByLevel.msoAnimateLevelNone, trigger);
                    try
                    {
                        if (seconds.HasValue)
                            added.Timing.Duration = seconds.Value;
                        Verify(sequence.Count == before + 1 &&
                            added.Timing.TriggerType == trigger &&
                            (!seconds.HasValue || Near(
                                added.Timing.Duration, seconds.Value, 0.05)),
                            "Animation");
                    }
                    catch
                    {
                        try { added.Delete(); } catch { }
                        throw;
                    }
                    return true;
                }
                default:
                    return false;
            }
        }
    }
}
