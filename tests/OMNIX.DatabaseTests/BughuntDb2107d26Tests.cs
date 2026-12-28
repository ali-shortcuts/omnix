using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

// db2107d26: page.numbers duplicate/alignment, non-print empty-arg
// defaults, print_area span cap, CF data-bar/icon-set extremes.
// Empty slide.hidden hid the slide, empty shape.rotate reset the
// rotation to 0, page.numbers stacked a new PAGE field on every
// call, print_area inherited the 10,000-cell rewrite cap (a real
// database print area was refused) with no span cap of its own,
// and data bars / icon sets accepted invisible colours and ranges
// too small to show anything.
internal static class BughuntDb2107d26Tests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }
    private static void Eq(object expected, object actual, string name)
    { _eq(expected, actual, name); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        PageNumbers(); HostEmptyDefaults(); ExcelEmptyDefaults();
        PrintArea(); CfDataBarIcon();
    }

    private static bool FeatureOk(string id, JObject args)
    {
        try { ExcelCapabilityPlan.ValidateFeatureArgs(id, args); return true; }
        catch (ArgumentException) { return false; }
    }

    private static bool CatalogOk(string id, JObject args)
    {
        try { ExcelCapabilityPlan.Validate(id, args); return true; }
        catch (ArgumentException) { return false; }
    }

    private static bool HostOk(string host, string id, JObject args)
    {
        try { return ExcelCapabilityPlan.ValidateHostArgs(host, id, args); }
        catch (ArgumentException) { return false; }
    }

    private static void PageNumbers()
    {
        // Alignment is the whole request: empty must not silently
        // centre, and Word's inside/outside alignments are real
        // page-number alignments the applier refused.
        Check(!HostOk("word", "page.numbers", new JObject()),
            "db2107 numbers: empty alignment refused, no centre reset");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = null }),
            "db2107 numbers: null alignment refused");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center" }),
            "db2107 numbers: explicit centre kept");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "inside" }),
            "db2107 numbers: inside alignment kept");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "Outside" }),
            "db2107 numbers: outside alignment kept");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "justify" }),
            "db2107 numbers: justify refused");
        // Duplicate handling decision (pure): re-applying must not
        // stack another PAGE field in the footer.
        Eq("add", ExcelCapabilityPlan.PageNumberPlan(0, null, "center"),
            "db2107 numbers: none existing -> add");
        Eq("keep", ExcelCapabilityPlan.PageNumberPlan(1, "center", "center"),
            "db2107 numbers: same alignment -> keep, no duplicate");
        Eq("realign", ExcelCapabilityPlan.PageNumberPlan(1, "left", "right"),
            "db2107 numbers: different alignment -> realign existing");
        Eq("collapse", ExcelCapabilityPlan.PageNumberPlan(3, "center", "center"),
            "db2107 numbers: stacked duplicates -> collapse to one");
        Eq("collapse", ExcelCapabilityPlan.PageNumberPlan(2, "left", "right"),
            "db2107 numbers: duplicates + new alignment -> collapse");
    }

    private static void HostEmptyDefaults()
    {
        // PowerPoint: a forgotten argument is not a hide/reset.
        Check(!HostOk("powerpoint", "slide.hidden", new JObject()),
            "db2107 ppt: empty slide.hidden refused, slide not hidden");
        Check(HostOk("powerpoint", "slide.hidden",
                new JObject { ["slide"] = 1, ["hidden"] = false }),
            "db2107 ppt: explicit unhide kept");
        Check(!HostOk("powerpoint", "shape.rotate",
                new JObject { ["shape"] = "Box1" }),
            "db2107 ppt: empty degrees refused, no 0-degree reset");
        Check(HostOk("powerpoint", "shape.rotate",
                new JObject { ["slide"] = 1, ["shape"] = "Box1", ["degrees"] = 0 }),
            "db2107 ppt: explicit 0 degrees kept");
        Check(!HostOk("powerpoint", "shape.rotate",
                new JObject { ["degrees"] = 400 }),
            "db2107 ppt: degrees past 360 refused");
        Check(!HostOk("powerpoint", "shape.transparency", new JObject()),
            "db2107 ppt: empty transparency refused, no opaque reset");
        Check(!HostOk("powerpoint", "shape.line_weight", new JObject()),
            "db2107 ppt: empty line weight refused");
        Check(!HostOk("powerpoint", "shape.shadow", new JObject()),
            "db2107 ppt: empty shadow refused");
        Check(!HostOk("powerpoint", "shape.lock_aspect", new JObject()),
            "db2107 ppt: empty lock-aspect refused");
        Check(!HostOk("powerpoint", "shape.visible", new JObject()),
            "db2107 ppt: empty shape.visible refused");
        Check(!HostOk("powerpoint", "slide.layout", new JObject()),
            "db2107 ppt: empty layoutIndex refused, no layout-1 reset");
        Check(HostOk("powerpoint", "slide.layout",
                new JObject { ["slide"] = 1, ["layoutIndex"] = 2 }),
            "db2107 ppt: explicit layout kept");
        Check(!HostOk("powerpoint", "slide.follow_master_background",
                new JObject()),
            "db2107 ppt: empty follow-master refused");
        Check(!HostOk("powerpoint", "text.paragraph", new JObject()),
            "db2107 ppt: empty paragraph alignment refused, no left reset");
        Check(!HostOk("powerpoint", "text.bullets", new JObject()),
            "db2107 ppt: empty bullets refused");
        Check(!HostOk("powerpoint", "text.autofit", new JObject()),
            "db2107 ppt: empty autofit refused, no none reset");
        Check(!HostOk("powerpoint", "transition.duration", new JObject()),
            "db2107 ppt: empty transition duration refused");
        Check(!HostOk("powerpoint", "transition.advance", new JObject()),
            "db2107 ppt: empty transition advance refused");
        Check(HostOk("powerpoint", "transition.advance",
                new JObject { ["slide"] = 1, ["enabled"] = true, ["seconds"] = 5 }),
            "db2107 ppt: explicit advance kept");
        Check(!HostOk("powerpoint", "transition.advance",
                new JObject { ["enabled"] = true }),
            "db2107 ppt: advance without seconds refused");
        Check(!HostOk("powerpoint", "slide.move", new JObject()),
            "db2107 ppt: empty slide.move index refused, no move-to-front");
        Check(!HostOk("powerpoint", "shape.zorder", new JObject()),
            "db2107 ppt: empty zorder refused, no bring-to-front");
        Check(!HostOk("powerpoint", "shape.align", new JObject()),
            "db2107 ppt: empty align refused, no align-left");
        Check(!HostOk("powerpoint", "shape.position", new JObject()),
            "db2107 ppt: empty shape.position refused, no false success");
        Check(HostOk("powerpoint", "shape.position",
                new JObject { ["slide"] = 1, ["left"] = 10 }),
            "db2107 ppt: partial position kept");
        Check(!HostOk("powerpoint", "shape.format", new JObject()),
            "db2107 ppt: empty shape.format refused, no false success");
        Check(!HostOk("powerpoint", "table.delete_row", new JObject()),
            "db2107 ppt: delete_row without row refused, row 1 kept");
        Check(!HostOk("powerpoint", "table.cell_text",
                new JObject { ["text"] = "x" }),
            "db2107 ppt: cell_text without row/column refused");
        Check(HostOk("powerpoint", "table.cell_text",
                new JObject { ["slide"] = 1, ["row"] = 1, ["column"] = 1, ["text"] = "x" }),
            "db2107 ppt: explicit cell_text kept");

        // Word siblings.
        Check(!HostOk("word", "selection.case", new JObject()),
            "db2107 word: empty case refused, no UPPER reset");
        Check(HostOk("word", "selection.case",
                new JObject { ["case"] = "lower" }),
            "db2107 word: explicit case kept");
        Check(!HostOk("word", "selection.language", new JObject()),
            "db2107 word: empty languageId refused, no 1033 reset");
        Check(!HostOk("word", "selection.border", new JObject()),
            "db2107 word: empty border flag refused");
        Check(!HostOk("word", "selection.highlight", new JObject()),
            "db2107 word: empty highlight refused, no yellow reset");
        Check(!HostOk("word", "paragraph.indent", new JObject()),
            "db2107 word: empty indent refused, no false success");
        Check(HostOk("word", "paragraph.indent",
                new JObject { ["left"] = 18 }),
            "db2107 word: partial indent kept");
        Check(!HostOk("word", "paragraph.pagination", new JObject()),
            "db2107 word: empty pagination refused, no false success");
        Check(!HostOk("word", "table.repeat_header", new JObject()),
            "db2107 word: empty repeat-header refused");
        Check(!HostOk("word", "table.row_height",
                new JObject { ["row"] = 1 }),
            "db2107 word: row_height without height refused");
        Check(!HostOk("word", "table.column_width",
                new JObject { ["column"] = 1 }),
            "db2107 word: column_width without width refused");
        Check(!HostOk("word", "table.cell_text",
                new JObject { ["text"] = "x" }),
            "db2107 word: cell_text without row/column refused");
        Check(!HostOk("word", "table.merge_cells", new JObject()),
            "db2107 word: empty merge refused");
        Check(!HostOk("word", "table.split_cell", new JObject()),
            "db2107 word: empty split refused, no 1x2 split");
        Check(!HostOk("word", "table.split_cell",
                new JObject { ["rows"] = 2, ["columns"] = 1 }),
            "db2107 word: split without row/column refused");
        Check(HostOk("word", "table.split_cell",
                new JObject { ["row"] = 1, ["column"] = 1,
                    ["rows"] = 2, ["columns"] = 1 }),
            "db2107 word: explicit split kept");
        Check(!HostOk("word", "content_control.add", new JObject()),
            "db2107 word: empty content-control type refused");
        Check(!HostOk("word", "toc.insert", new JObject()),
            "db2107 word: empty toc levels refused");
        Check(!HostOk("word", "caption.insert", new JObject()),
            "db2107 word: empty caption label refused, no Figure reset");
        Check(!HostOk("word", "selection.style", new JObject()),
            "db2107 word: empty style refused, no Normal reset");
        Check(!HostOk("word", "selection.bullets", new JObject()),
            "db2107 word: empty bullets refused");
        Check(!HostOk("word", "selection.numbering", new JObject()),
            "db2107 word: empty numbering refused");
        Check(!HostOk("word", "review.track_changes", new JObject()),
            "db2107 word: empty track-changes refused, not switched on");
        Check(!HostOk("word", "table.autofit", new JObject()),
            "db2107 word: empty autofit mode refused");
        Check(!HostOk("word", "selection.font", new JObject()),
            "db2107 word: empty selection.font refused, no false success");
        Check(!HostOk("word", "selection.paragraph", new JObject()),
            "db2107 word: empty selection.paragraph refused");
        // PowerPoint lane siblings (fresh hunt).
        Check(!HostOk("powerpoint", "slide.follow_master_graphics",
                new JObject()),
            "db2107 ppt: empty master-graphics refused");
        Check(!HostOk("powerpoint", "slide.slide_number", new JObject()),
            "db2107 ppt: empty slide-number refused");
        Check(!HostOk("powerpoint", "chart.data_labels", new JObject()),
            "db2107 ppt: empty data-labels refused");
        Check(!HostOk("powerpoint", "transition.apply_all", new JObject()),
            "db2107 ppt: empty apply-all refused, no fade everywhere");
        Check(HostOk("powerpoint", "transition.apply_all",
                new JObject { ["type"] = "fade" }),
            "db2107 ppt: explicit apply-all kept");
        Check(!HostOk("powerpoint", "section.delete", new JObject()),
            "db2107 ppt: section.delete without section refused");
        Check(!HostOk("powerpoint", "table.row_height",
                new JObject { ["row"] = 1 }),
            "db2107 ppt: row_height without height refused");
        Check(!HostOk("powerpoint", "table.split_cell", new JObject()),
            "db2107 ppt: empty split_cell refused");
        // Unknown ids are not this validator's business.
        Check(!HostOk("word", "paragraph.write", new JObject()),
            "db2107 host: unknown id not claimed");
    }

    private static void ExcelEmptyDefaults()
    {
        Check(!FeatureOk("view.gridlines", new JObject()),
            "db2107 excel: empty gridlines refused");
        Check(FeatureOk("view.gridlines",
                new JObject { ["visible"] = false }),
            "db2107 excel: explicit gridlines kept");
        Check(!FeatureOk("view.headings", new JObject()),
            "db2107 excel: empty headings refused");
        Check(!FeatureOk("view.zoom", new JObject()),
            "db2107 excel: empty zoom refused, no 100% reset");
        Check(FeatureOk("view.zoom", new JObject { ["percent"] = 100 }),
            "db2107 excel: explicit 100% zoom kept");
        Check(!FeatureOk("worksheet.move", new JObject()),
            "db2107 excel: empty move index refused, no move-to-front");
        Check(!FeatureOk("worksheet.visibility", new JObject()),
            "db2107 excel: empty visibility state refused, no unhide");
        Check(!FeatureOk("range.hide_rows",
                new JObject { ["address"] = "A1:B2" }),
            "db2107 excel: hide_rows without hidden refused");
        Check(!FeatureOk("range.hide_columns",
                new JObject { ["address"] = "A1:B2" }),
            "db2107 excel: hide_columns without hidden refused");
        Check(!FeatureOk("table.totals",
                new JObject { ["name"] = "T1" }),
            "db2107 excel: totals without visible refused");
        Check(!FeatureOk("chart.data_labels",
                new JObject { ["name"] = "C1" }),
            "db2107 excel: data_labels without visible refused");
        Check(!FeatureOk("chart.type", new JObject { ["name"] = "C1" }),
            "db2107 excel: chart.type without type refused, no column reset");
        Check(!FeatureOk("chart.legend",
                new JObject { ["name"] = "C1", ["position"] = "left" }),
            "db2107 excel: legend position-only refused, no show reset");
        Check(FeatureOk("chart.legend",
                new JObject { ["name"] = "C1", ["visible"] = true,
                    ["position"] = "left" }),
            "db2107 excel: explicit legend kept");
        Check(!CatalogOk("shape.rotate", new JObject { ["shape"] = "Box1" }),
            "db2107 excel: shape.rotate without degrees refused");
        Check(CatalogOk("shape.rotate",
                new JObject { ["shape"] = "Box1", ["degrees"] = 45 }),
            "db2107 excel: explicit rotate kept");
        Check(!CatalogOk("shape.zorder", new JObject { ["shape"] = "Box1" }),
            "db2107 excel: shape.zorder without position refused");
        Check(!CatalogOk("pivot.layout", new JObject { ["name"] = "P1" }),
            "db2107 excel: pivot.layout without layout refused");
    }

    private static void PrintArea()
    {
        Func<string, bool> ok = address => FeatureOk("print_area.set",
            new JObject { ["sheet"] = "Data", ["address"] = address });
        Check(ok("A1:J100"), "db2107 print_area: ordinary area kept");
        // A print area rewrites nothing: the 10,000-cell rewrite
        // cap refused a real database print area.
        Check(ok("A1:J5000"),
            "db2107 print_area: 50000-cell database area kept");
        Check(ok("$A$1:$J$5000"),
            "db2107 print_area: absolute form kept");
        Check(ok("A1:B2,D1:E2"),
            "db2107 print_area: multi-area kept");
        Check(ok("$1:$100"), "db2107 print_area: whole rows kept");
        Check(ok("$A:$J"), "db2107 print_area: whole columns kept");
        // Span caps of its own: whole-sheet / absurd spans are a
        // broken printout, not a print area.
        Check(!ok("A1:XFD1048576"),
            "db2107 print_area: whole sheet refused");
        Check(!ok("A1:A200000"),
            "db2107 print_area: 200000-row span refused");
        Check(!ok("A1:ZZZ1"),
            "db2107 print_area: 18278-column span refused");
        Check(!ok("$1:$1048576"),
            "db2107 print_area: all rows refused");
        Check(!ok("$A:$XFD"),
            "db2107 print_area: all columns refused");
        Check(!ok("A1:B2,A2:C3"),
            "db2107 print_area: overlapping areas refused");
        Check(!ok("A1:B2,A1:B2"),
            "db2107 print_area: duplicate area refused");
        Check(!ok("B2:A1"), "db2107 print_area: reversed area refused");
        Check(!ok("Sheet2!A1:B2"),
            "db2107 print_area: sheet qualifier refused");
        Check(!ok(""), "db2107 print_area: empty refused");
        Check(!ok("A1:B2,"), "db2107 print_area: trailing comma refused");
        Eq("$A$1:$J$5000", ExcelCapabilityPlan.PrintAreaAddress(
                new JObject { ["address"] = "a1:j5000" }),
            "db2107 print_area: canonical absolute form");
        Eq("$A$1:$B$2,$D$1:$E$2", ExcelCapabilityPlan.PrintAreaAddress(
                new JObject { ["address"] = "A1:B2, D1:E2" }),
            "db2107 print_area: canonical multi-area form");
    }

    private static void CfDataBarIcon()
    {
        // A white data bar on white cells is invisible: success
        // that shows nothing.
        Check(!CatalogOk("conditional.data_bar", new JObject
            { ["address"] = "A1:A9", ["color"] = "#FFFFFF" }),
            "db2107 cf: white data bar refused");
        Check(!CatalogOk("conditional.data_bar", new JObject
            { ["address"] = "A1:A9", ["color"] = "#FEFEFE" }),
            "db2107 cf: near-white data bar refused");
        Check(CatalogOk("conditional.data_bar", new JObject
            { ["address"] = "A1:A9", ["color"] = "#638EC6" }),
            "db2107 cf: ordinary data bar kept");
        // Ranges too small to show a scale/bar/icons.
        Check(!CatalogOk("conditional.data_bar", new JObject
            { ["address"] = "A1", ["color"] = "#638EC6" }),
            "db2107 cf: data bar on one cell refused");
        Check(CatalogOk("conditional.data_bar", new JObject
            { ["address"] = "A1:A2", ["color"] = "#638EC6" }),
            "db2107 cf: data bar on two cells kept");
        Check(!CatalogOk("conditional.icon_set", new JObject
            { ["address"] = "A1:A2", ["set"] = "arrows" }),
            "db2107 cf: three icons on two cells refused");
        Check(CatalogOk("conditional.icon_set", new JObject
            { ["address"] = "A1:A3", ["set"] = "arrows" }),
            "db2107 cf: three icons on three cells kept");
        Check(!CatalogOk("conditional.color_scale", new JObject
            { ["address"] = "A1", ["minColor"] = "#FF0000",
              ["maxColor"] = "#00FF00" }),
            "db2107 cf: colour scale on one cell refused");
        Check(CatalogOk("conditional.color_scale", new JObject
            { ["address"] = "A1:A2", ["minColor"] = "#FF0000",
              ["maxColor"] = "#00FF00" }),
            "db2107 cf: colour scale on two cells kept");
    }
}
