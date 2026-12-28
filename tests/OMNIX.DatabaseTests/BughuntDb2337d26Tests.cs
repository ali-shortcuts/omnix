using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

// db2337d26: CF priority/theme/shadow identity, page.numbers
// header position, PowerPoint slide required. An identical CF
// rule buried under a conflicting/StopIfTrue rule was "already
// applied" while never showing; theme-coloured scale/data-bar
// stops and shadowed/outline fonts were called identical to the
// plain RGB rule; page numbers could only go in the footer (a
// header request silently numbered the footer); every PPT
// applier defaulted slide=1, so slide.delete/notes.clear with a
// forgotten slide hit slide 1.
internal static class BughuntDb2337d26Tests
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
        CfIdentity(); PageNumbersHeader(); PptSlideRequired();
        CatalogDefaults();
    }

    private static bool HostOk(string host, string id, JObject args)
    {
        try { return ExcelCapabilityPlan.ValidateHostArgs(host, id, args); }
        catch (ArgumentException) { return false; }
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "Tools", "Tools.cs")))
                break;
            cwd = Path.GetDirectoryName(cwd);
        }
        string path = cwd ?? Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static void CfIdentity()
    {
        // Colour scale: theme/tint split identity, plain matches.
        string plain = ExcelCapabilityPlan.CfColorScaleSignature(
            new[] { 1, 2 }, new[] { 6, 7 }, new[] { 0.0, 0.0 },
            false, new[] { -1, -1 }, new[] { 0.0, 0.0 });
        Eq(plain, ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 1, 2 }, new[] { 6, 7 }, new[] { 0.0, 0.0 },
                false),
            "db2337 cf scale: plain RGB matches wanted");
        Check(plain != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 1, 2 }, new[] { 6, 7 }, new[] { 0.0, 0.0 },
                false, new[] { 4, -1 }, new[] { 0.0, 0.0 }),
            "db2337 cf scale: theme stop differs");
        Check(plain != ExcelCapabilityPlan.CfColorScaleSignature(
                new[] { 1, 2 }, new[] { 6, 7 }, new[] { 0.0, 0.0 },
                false, new[] { 4, -1 }, new[] { 0.4, 0.0 }),
            "db2337 cf scale: theme+tint stop differs");
        // Data bar: theme particles split identity.
        string bar = ExcelCapabilityPlan.CfDataBarSignature(7, 7, 0,
            8, 0, false, false,
            ExcelCapabilityPlan.CfDataBarWantedParticles(),
            ExcelCapabilityPlan.CfDataBarWantedColorParticles());
        int[] themed = ExcelCapabilityPlan
            .CfDataBarWantedColorParticles();
        themed[0] = 5; themed[1] = 400;
        Check(bar != ExcelCapabilityPlan.CfDataBarSignature(7, 7, 0,
                8, 0, false, false,
                ExcelCapabilityPlan.CfDataBarWantedParticles(),
                themed),
            "db2337 cf bar: theme bar colour differs");
        int[] negThemed = ExcelCapabilityPlan
            .CfDataBarWantedColorParticles();
        negThemed[4] = 9;
        Check(bar != ExcelCapabilityPlan.CfDataBarSignature(7, 7, 0,
                8, 0, false, false,
                ExcelCapabilityPlan.CfDataBarWantedParticles(),
                negThemed),
            "db2337 cf bar: theme negative colour differs");
        // Fill-only format: shadow/outline split identity.
        string fmt = ExcelCapabilityPlan.CfWantedFormatSignature();
        Check(fmt != ExcelCapabilityPlan.CfFormatSignature(1, -1, 0,
                "", 0, -1, -1, 0, null, null, 0, null, null, null,
                "", new int[8], true, null),
            "db2337 cf format: shadow font differs");
        Check(fmt != ExcelCapabilityPlan.CfFormatSignature(1, -1, 0,
                "", 0, -1, -1, 0, null, null, 0, null, null, null,
                "", new int[8], null, true),
            "db2337 cf format: outline font differs");
        Eq(fmt, ExcelCapabilityPlan.CfFormatSignature(1, -1, 0, "",
                0, -1, -1, 0, false, false, 0, false, false, false,
                "", new int[8], false, false),
            "db2337 cf format: plain shadow/outline matches");
        // Priority: re-apply promotes, never stacks or no-ops.
        string excel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        Check(excel.Contains("PromoteIdenticalRule") &&
              excel.Contains("CfSetPriority(rule, 1)"),
            "db2337 cf priority: identical rule promoted to 1");
        Check(!excel.Contains("return HasIdenticalRule(r,"),
            "db2337 cf priority: no identity check without promote");
        string ext = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        Check(ext.Contains("PromoteIdenticalRule(r,\"cell_value\"") &&
              ext.Contains("PromoteIdenticalRule(r,\"formula\""),
            "db2337 cf priority: cell_value/formula promote too");
        Check(excel.Contains("TintAndShade = 0") &&
              excel.Contains("Font.Shadow = false"),
            "db2337 cf identity: applier sets tint/shadow plain");
    }

    private static void PageNumbersHeader()
    {
        Eq("footer", ExcelCapabilityPlan.PageNumberPosition(""),
            "db2337 numbers: unnamed position is footer");
        Eq("footer", ExcelCapabilityPlan.PageNumberPosition(null),
            "db2337 numbers: null position is footer");
        Eq("header", ExcelCapabilityPlan.PageNumberPosition(" Header "),
            "db2337 numbers: header position kept");
        Eq(null, ExcelCapabilityPlan.PageNumberPosition("top"),
            "db2337 numbers: unknown position refused");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["position"] = "header" }),
            "db2337 numbers: position=header valid");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["position"] = "header",
                    ["firstPage"] = false, ["format"] = "romanLower" }),
            "db2337 numbers: header with firstPage/format valid");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["position"] = "top" }),
            "db2337 numbers: position=top refused");
        string ext = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        Check(ext.Contains("section.Headers[") &&
              ext.Contains("position=footer|header (default footer)"),
            "db2337 numbers: header stories applied + documented");
    }

    private static void PptSlideRequired()
    {
        // Destructive slide-targeting ids refuse a forgotten slide.
        foreach (string id in new[]
            { "slide.delete", "slide.duplicate", "slide.move",
              "slide.hidden", "notes.clear", "notes.set",
              "animation.clear", "animation.fade", "shape.delete",
              "shape.text", "table.add", "table.add_row",
              "transition.fade", "transition.set",
              "picture.insert", "chart.insert", "section.add",
              "hyperlink.add", "text.font" })
            Check(!HostOk("powerpoint", id, new JObject()),
                "db2337 ppt: " + id + " without slide refused");
        // slide.delete has no extra arg rule (returns false =
        // other lane owns it), but naming the slide must not throw.
        bool kept = true;
        try
        {
            ExcelCapabilityPlan.ValidateHostArgs("powerpoint",
                "slide.delete", new JObject { ["slide"] = 3 });
        }
        catch (ArgumentException) { kept = false; }
        Check(kept, "db2337 ppt: slide.delete with slide kept");
        Check(!HostOk("powerpoint", "slide.delete",
                new JObject { ["slide"] = 0 }),
            "db2337 ppt: slide=0 refused");
        Check(!HostOk("powerpoint", "slide.delete",
                new JObject { ["slide"] = "x" }),
            "db2337 ppt: non-numeric slide refused");
        // Non-slide-targeting ids stay slide-free.
        Check(!ExcelCapabilityPlan.PptSlideTargeting("slide.add") &&
              !ExcelCapabilityPlan.PptSlideTargeting(
                  "presentation.size") &&
              !ExcelCapabilityPlan.PptSlideTargeting(
                  "transition.apply_all") &&
              !ExcelCapabilityPlan.PptSlideTargeting(
                  "section.delete"),
            "db2337 ppt: append/size/all/section need no slide");
        Check(ExcelCapabilityPlan.PptSlideTargeting("slide.delete") &&
              ExcelCapabilityPlan.PptSlideTargeting("notes.clear"),
            "db2337 ppt: targeting list covers destructive ids");
    }

    private static void CatalogDefaults()
    {
        string ext = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        Check(ext.Contains("levels required"),
            "db2337 catalog: toc levels required documented");
        Check(ext.Contains("type required"),
            "db2337 catalog: content control type required");
        Check(ext.Contains("label required"),
            "db2337 catalog: caption label required");
        // Validation matches the documented requirement.
        Check(!HostOk("word", "toc.insert", new JObject()),
            "db2337 catalog: toc without levels refused");
        Check(!HostOk("word", "content_control.add", new JObject()),
            "db2337 catalog: content control without type refused");
        Check(!HostOk("word", "caption.insert", new JObject()),
            "db2337 catalog: caption without label refused");
    }
}
