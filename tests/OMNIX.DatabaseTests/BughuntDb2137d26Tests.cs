using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

// db2137d26: CF rule identity (min/max criteria, ReverseOrder,
// ShowIconOnly/ShowBarOnly, StopIfTrue), documented Excel catalog
// defaults, textbox/line geometric defaults, page.numbers in
// unlinked sections and first/even footers. A colour scale with
// the same colours but number bounds, a data bar with fixed
// min/max, or a reversed icon set was called "already applied"
// and the requested rule never landed; empty textbox/line calls
// created invisible/default geometry; page numbers landed only in
// the selection section's primary footer.
internal static class BughuntDb2137d26Tests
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
        CfIdentity(); CatalogDefaults(); TextboxLine(); PageNumbers();
    }

    private static bool HostOk(string host, string id, JObject args)
    {
        try { return ExcelCapabilityPlan.ValidateHostArgs(host, id, args); }
        catch (ArgumentException) { return false; }
    }

    private static bool FeatureOk(string id, JObject args)
    {
        try { ExcelCapabilityPlan.ValidateFeatureArgs(id, args); return true; }
        catch (ArgumentException) { return false; }
    }

    // XlConditionValueTypes: Number=0 Percent=1 Formula=2
    // Percentile=3 LowestValue=4 HighestValue=5 AutomaticMin=6
    // AutomaticMax=7. XlFormatConditionOperator GreaterEqual=7.
    private static void CfIdentity()
    {
        // Colour scale: colours alone are not identity — the
        // min/mid/max criterion type+value decide what the scale
        // means. Wanted = lowest / percentile-50 / highest.
        string wanted = ExcelCapabilityPlan.CfColorScaleSignature(
            new[] { 111, 222, 333 }, new[] { 4, 3, 5 },
            new[] { 0.0, 50.0, 0.0 }, false);
        Eq(wanted, ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 111, 222, 333 }, new[] { 4, 3, 5 },
                new[] { 0.0, 50.0, 0.0 }, false),
            "db2137 cf scale: identical rule matches");
        Check(wanted != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 111, 222, 333 }, new[] { 0, 3, 5 },
                new[] { 0.0, 50.0, 0.0 }, false),
            "db2137 cf scale: number min is not lowest-value min");
        Check(wanted != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 111, 222, 333 }, new[] { 4, 3, 0 },
                new[] { 0.0, 50.0, 100.0 }, false),
            "db2137 cf scale: number max is not highest-value max");
        Check(wanted != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 111, 222, 333 }, new[] { 4, 0, 5 },
                new[] { 0.0, 50.0, 0.0 }, false),
            "db2137 cf scale: number mid is not percentile mid");
        Check(wanted != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 111, 222, 333 }, new[] { 4, 3, 5 },
                new[] { 0.0, 25.0, 0.0 }, false),
            "db2137 cf scale: percentile 25 mid differs");
        Check(wanted != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 111, 222, 333 }, new[] { 4, 3, 5 },
                new[] { 0.0, 50.0, 0.0 }, true),
            "db2137 cf scale: StopIfTrue differs");
        Check(wanted != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 111, 333 }, new[] { 4, 5 },
                new[] { 0.0, 0.0 }, false),
            "db2137 cf scale: two-stop differs from three-stop");

        // Data bar: colour alone is not identity.
        string bar = ExcelCapabilityPlan.CfDataBarSignature(
            999, 6, 0, 7, 0, false, false);
        Eq(bar, ExcelCapabilityPlan.CfDataBarSignature(
                999, 6, 0, 7, 0, false, false),
            "db2137 cf bar: identical rule matches");
        Check(bar != ExcelCapabilityPlan.CfDataBarSignature(
                999, 0, 0, 7, 0, false, false),
            "db2137 cf bar: fixed min 0 is not automatic min");
        Check(bar != ExcelCapabilityPlan.CfDataBarSignature(
                999, 6, 0, 0, 100, false, false),
            "db2137 cf bar: fixed max differs");
        Check(bar != ExcelCapabilityPlan.CfDataBarSignature(
                999, 6, 0, 7, 0, true, false),
            "db2137 cf bar: ShowBarOnly differs");
        Check(bar != ExcelCapabilityPlan.CfDataBarSignature(
                999, 6, 0, 7, 0, false, true),
            "db2137 cf bar: StopIfTrue differs");

        // Icon set: set id alone is not identity.
        string icons = ExcelCapabilityPlan.CfIconSetSignature(
            5, false, false, new[] { 1, 1 }, new[] { 7, 7 },
            new[] { 67.0, 33.0 }, false);
        Eq(icons, ExcelCapabilityPlan.CfIconSetSignature(
                5, false, false, new[] { 1, 1 }, new[] { 7, 7 },
                new[] { 67.0, 33.0 }, false),
            "db2137 cf icons: identical rule matches");
        Check(icons != ExcelCapabilityPlan.CfIconSetSignature(
                5, true, false, new[] { 1, 1 }, new[] { 7, 7 },
                new[] { 67.0, 33.0 }, false),
            "db2137 cf icons: ReverseOrder differs");
        Check(icons != ExcelCapabilityPlan.CfIconSetSignature(
                5, false, true, new[] { 1, 1 }, new[] { 7, 7 },
                new[] { 67.0, 33.0 }, false),
            "db2137 cf icons: ShowIconOnly differs");
        Check(icons != ExcelCapabilityPlan.CfIconSetSignature(
                5, false, false, new[] { 1, 1 }, new[] { 7, 7 },
                new[] { 80.0, 50.0 }, false),
            "db2137 cf icons: thresholds differ");
        Check(icons != ExcelCapabilityPlan.CfIconSetSignature(
                5, false, false, new[] { 0, 0 }, new[] { 7, 7 },
                new[] { 67.0, 33.0 }, false),
            "db2137 cf icons: number criteria differ from percent");
        Check(icons != ExcelCapabilityPlan.CfIconSetSignature(
                5, false, false, new[] { 1, 1 }, new[] { 7, 7 },
                new[] { 67.0, 33.0 }, true),
            "db2137 cf icons: StopIfTrue differs");
    }

    private static void CatalogDefaults()
    {
        // Defaults the code silently applies must be the defaults
        // the catalog documents to the model.
        Func<string, string, bool> documents = (id, fragment) =>
        {
            var e = ExcelCapabilityPlan.Find(id);
            return e != null && e.Arguments.Contains(fragment);
        };
        Check(documents("conditional.between", "min=0"),
            "db2137 catalog: between min default documented");
        Check(documents("conditional.between", "max=100"),
            "db2137 catalog: between max default documented");
        Check(documents("conditional.color_scale", "minColor=#F8696B"),
            "db2137 catalog: scale min colour default documented");
        Check(documents("conditional.color_scale", "maxColor=#63BE7B"),
            "db2137 catalog: scale max colour default documented");
        Check(documents("conditional.color_scale", "#FFEB84"),
            "db2137 catalog: scale mid colour default documented");
        Check(documents("conditional.top10", "rank=10"),
            "db2137 catalog: top10 rank default documented");
        Check(documents("validation.text_length", "min=0"),
            "db2137 catalog: text-length min default documented");
        Check(documents("validation.text_length", "max=255"),
            "db2137 catalog: text-length max default documented");
        Check(documents("filter.top_items", "count=10"),
            "db2137 catalog: filter top count default documented");
    }

    private static void TextboxLine()
    {
        // An empty text box is invisible: success that shows
        // nothing, at default geometry nobody asked for.
        Check(!HostOk("word", "textbox.add", new JObject()),
            "db2137 word: empty textbox refused");
        Check(!HostOk("word", "textbox.add",
                new JObject { ["text"] = "   " }),
            "db2137 word: blank textbox refused");
        Check(HostOk("word", "textbox.add",
                new JObject { ["text"] = "Note" }),
            "db2137 word: textbox with text kept");
        Check(!HostOk("word", "textbox.add",
                new JObject { ["text"] = "Note", ["width"] = 2 }),
            "db2137 word: 2pt-wide textbox refused, text clipped");
        Check(!HostOk("word", "textbox.add",
                new JObject { ["text"] = "Note", ["height"] = 2 }),
            "db2137 word: 2pt-high textbox refused");
        Check(!HostOk("word", "textbox.add",
                new JObject { ["text"] = new string('x', 10001) }),
            "db2137 word: oversized textbox text refused");
        Check(!HostOk("powerpoint", "shape.textbox", new JObject()),
            "db2137 ppt: empty textbox refused");
        Check(HostOk("powerpoint", "shape.textbox",
                new JObject { ["slide"] = 1, ["text"] = "Title" }),
            "db2137 ppt: textbox with text kept");
        Check(!HostOk("powerpoint", "shape.textbox",
                new JObject { ["text"] = "Title", ["width"] = 2 }),
            "db2137 ppt: 2pt-wide textbox refused");

        // Lines: forgotten coordinates drew a default line at
        // 10,10-200,10; a zero-length line is invisible.
        Check(!HostOk("powerpoint", "line.add", new JObject()),
            "db2137 ppt: empty line refused, no default line");
        Check(!HostOk("powerpoint", "line.add",
                new JObject { ["x1"] = 10, ["y1"] = 10,
                    ["x2"] = 200 }),
            "db2137 ppt: line without y2 refused");
        Check(!HostOk("powerpoint", "line.add",
                new JObject { ["x1"] = 10, ["y1"] = 10,
                    ["x2"] = 10, ["y2"] = 10 }),
            "db2137 ppt: zero-length line refused");
        Check(HostOk("powerpoint", "line.add",
                new JObject { ["slide"] = 1, ["x1"] = 10, ["y1"] = 10,
                    ["x2"] = 200, ["y2"] = 10 }),
            "db2137 ppt: explicit line kept");
        Check(!HostOk("powerpoint", "connector.add", new JObject()),
            "db2137 ppt: empty connector refused");
        Check(!HostOk("powerpoint", "connector.add",
                new JObject { ["x1"] = 5, ["y1"] = 5,
                    ["x2"] = 5, ["y2"] = 5 }),
            "db2137 ppt: zero-length connector refused");

        // Shape creation: forgotten type drew a default rectangle.
        Check(!HostOk("powerpoint", "shape.add", new JObject()),
            "db2137 ppt: empty shape.add refused, no rectangle");
        Check(HostOk("powerpoint", "shape.add",
                new JObject { ["slide"] = 1, ["type"] = "ellipse" }),
            "db2137 ppt: explicit shape kept");
        Check(!FeatureOk("shape.add", new JObject()),
            "db2137 excel: empty shape.add refused, no rectangle");
        Check(FeatureOk("shape.add",
                new JObject { ["type"] = "ellipse" }),
            "db2137 excel: explicit shape kept");
    }

    private static void PageNumbers()
    {
        // Which footers carry their own page number: first-page
        // and even-page footers are separate stories in Word, so
        // numbering only the primary footer left those pages
        // unnumbered while reporting success.
        Eq("primary",
            ExcelCapabilityPlan.PageNumberFooterKinds(false, false),
            "db2137 numbers: plain section, primary only");
        Eq("primary,first",
            ExcelCapabilityPlan.PageNumberFooterKinds(true, false),
            "db2137 numbers: different-first adds first footer");
        Eq("primary,even",
            ExcelCapabilityPlan.PageNumberFooterKinds(false, true),
            "db2137 numbers: odd/even adds even footer");
        Eq("primary,first,even",
            ExcelCapabilityPlan.PageNumberFooterKinds(true, true),
            "db2137 numbers: both flags, all three footers");
        // Unlinked sections do not inherit the number.
        Check(ExcelCapabilityPlan.PageNumberSectionNeedsOwn(1, true),
            "db2137 numbers: first section always own");
        Check(ExcelCapabilityPlan.PageNumberSectionNeedsOwn(2, false),
            "db2137 numbers: unlinked section needs own");
        Check(!ExcelCapabilityPlan.PageNumberSectionNeedsOwn(2, true),
            "db2137 numbers: linked section inherits");
        Check(!ExcelCapabilityPlan.PageNumberSectionNeedsOwn(5, true),
            "db2137 numbers: later linked section inherits");
    }
}
