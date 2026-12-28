using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// db0107d27: CF pivot-scope identity (PTCondition/ScopeType/
// Formula) + icon PercentileValues identity. The sheet hash
// already fingerprinted these particles, but identical-rule
// detection ignored them for every kind: a PivotTable-scoped
// colour scale / data bar / icon set (or a percentile-threshold
// icon set) with the same colours/thresholds on the same
// AppliesTo was called "already applied", so the plain rule the
// model asked for never landed and the pivot rule kept
// following its field. The icon applier also never set
// PercentileValues, so its own percent thresholds could read
// back as percentile ones.
internal static class BughuntDb0107d27Tests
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
        CfScopeIdentity(); IconPercentileIdentity();
        CatalogDefaults();
        DatabaseStages(); ErrorLiterals();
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

    private static void CfScopeIdentity()
    {
        string wanted = ExcelCapabilityPlan.CfScopeWantedSignature();
        // Plain spellings of the rule the applier creates:
        // xlSelectionScope (0), not a pivot condition, and a
        // Formula that is empty or merely restates AppliesTo
        // (Excel spells it with $, sheet prefix and '=').
        Eq(wanted, ExcelCapabilityPlan.CfScopeSignature(
                0, false, null, "$A$1:$A$10"),
            "db0107 cf scope: plain empty formula matches wanted");
        Eq(wanted, ExcelCapabilityPlan.CfScopeSignature(
                0, false, "", "$A$1:$A$10"),
            "db0107 cf scope: plain blank formula matches wanted");
        Eq(wanted, ExcelCapabilityPlan.CfScopeSignature(
                0, false, "=$A$1:$A$10", "$A$1:$A$10"),
            "db0107 cf scope: formula restating AppliesTo is plain");
        Eq(wanted, ExcelCapabilityPlan.CfScopeSignature(
                0, false, "='My Sheet'!$a$1:$a$10", "$A$1:$A$10"),
            "db0107 cf scope: sheet-prefixed AppliesTo is plain");
        Eq(wanted, ExcelCapabilityPlan.CfScopeSignature(
                0, false, "=A1:A10", "$A$1:$A$10"),
            "db0107 cf scope: relative AppliesTo spelling is plain");
        // Pivot particles split identity.
        Check(wanted != ExcelCapabilityPlan.CfScopeSignature(
                0, true, null, "$A$1:$A$10"),
            "db0107 cf scope: PTCondition rule is not plain");
        Check(wanted != ExcelCapabilityPlan.CfScopeSignature(
                1, false, null, "$A$1:$A$10"),
            "db0107 cf scope: xlFieldsScope is not plain");
        Check(wanted != ExcelCapabilityPlan.CfScopeSignature(
                2, false, null, "$A$1:$A$10"),
            "db0107 cf scope: xlDataFieldScope is not plain");
        Check(wanted != ExcelCapabilityPlan.CfScopeSignature(
                0, false,
                "=GETPIVOTDATA(\"Sum of Sales\",$A$1)",
                "$A$1:$A$10"),
            "db0107 cf scope: pivot formula is not plain");
        Check(wanted != ExcelCapabilityPlan.CfScopeSignature(
                0, false, "=$B$1:$B$10", "$A$1:$A$10"),
            "db0107 cf scope: formula for another range differs");
        Check(ExcelCapabilityPlan.CfScopeSignature(
                1, true, "=GETPIVOTDATA(\"X\",$A$1)", "$A$1:$A$10") !=
              ExcelCapabilityPlan.CfScopeSignature(
                2, true, "=GETPIVOTDATA(\"X\",$A$1)", "$A$1:$A$10"),
            "db0107 cf scope: field vs data-field scope differ");
        // Live wiring: every identical-rule branch checks scope,
        // and the applier pins the plain particles explicitly.
        string excel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        int scopeChecks = 0, at = 0;
        while ((at = excel.IndexOf("CfPlainScope(", at,
                StringComparison.Ordinal)) >= 0)
        { scopeChecks++; at++; }
        Check(scopeChecks >= 7,
            "db0107 cf scope: all rule kinds check scope live",
            "CfPlainScope sites=" + scopeChecks);
        Check(excel.Contains("xlSelectionScope"),
            "db0107 cf scope: applier pins xlSelectionScope");
        Check(excel.Contains("PercentileValues = false"),
            "db0107 cf scope: applier pins PercentileValues false");
    }

    private static void IconPercentileIdentity()
    {
        string percent = ExcelCapabilityPlan.CfIconSetSignature(
            1, false, false, new[] { 3, 3 }, new[] { 7, 7 },
            new[] { 67.0, 33.0 }, false, new[] { 1, 2, 3 }, false);
        string percentile = ExcelCapabilityPlan.CfIconSetSignature(
            1, false, false, new[] { 3, 3 }, new[] { 7, 7 },
            new[] { 67.0, 33.0 }, false, new[] { 1, 2, 3 }, true);
        Check(percent != percentile,
            "db0107 icons: percentile thresholds differ from percent");
        // The wanted signature the applier passes (existing
        // overload) is the percent one.
        Eq(percent, ExcelCapabilityPlan.CfIconSetSignature(
                1, false, false, new[] { 3, 3 }, new[] { 7, 7 },
                new[] { 67.0, 33.0 }, false, new[] { 1, 2, 3 }),
            "db0107 icons: wanted signature is percent, not percentile");
        string excel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        Check(excel.Contains("ic.PercentileValues"),
            "db0107 icons: live PercentileValues read in identity");
        string host = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(host.Contains("ic.PercentileValues") &&
              host.Contains("PTCondition") &&
              host.Contains("cs.Formula") &&
              host.Contains("db.Formula") &&
              host.Contains("ic.Formula"),
            "db0107 cf hash: PT/Formula/PercentileValues fingerprinted");
    }

    private static bool Throws(Action act)
    {
        try { act(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void CatalogDefaults()
    {
        // PPT expansion lane: slide defaulted to 1 for these 15
        // ids (absent from PptSlideTargeting), so a forgotten
        // slide silently wrote to slide 1.
        string[] slideIds =
        {
            "slide.layout_by_name", "slide.footer", "shape.group",
            "shape.ungroup", "shape.alt_text", "picture.crop",
            "text.direction", "table.merge_cells", "table.banding",
            "chart.title", "chart.legend", "chart.type",
            "notes.append", "notes.direction", "animation.set"
        };
        foreach (string id in slideIds)
        {
            Check(ExcelCapabilityPlan.PptSlideTargeting(id),
                "db0107 catalog: slide required for " + id);
            Check(Throws(() => ExcelCapabilityPlan.ValidateHostArgs(
                    "powerpoint", id, new JObject())),
                "db0107 catalog: forgotten slide refused for " + id);
        }
        // Merge rectangle defaulted to cell 1,1.
        Check(Throws(() => ExcelCapabilityPlan.ValidateHostArgs(
                "powerpoint", "table.merge_cells",
                JObject.Parse("{\"slide\":1,\"endRow\":2}"))),
            "db0107 catalog: merge rectangle corners required");
        // Word empty-text success: omitted text inserted nothing
        // / added empty comment/footnote and reported success;
        // omitted replace deleted every match.
        foreach (string id in new[]
            { "text.insert_before", "text.insert_after",
              "comment.add", "footnote.add", "endnote.add" })
            Check(Throws(() => ExcelCapabilityPlan.ValidateHostArgs(
                    "word", id, new JObject())),
                "db0107 catalog: text required for " + id);
        Check(Throws(() => ExcelCapabilityPlan.ValidateHostArgs(
                "word", "text.find_replace",
                JObject.Parse("{\"find\":\"x\"}"))),
            "db0107 catalog: replace required (empty deletes)");
        Check(!Throws(() => ExcelCapabilityPlan.ValidateHostArgs(
                "word", "text.find_replace",
                JObject.Parse("{\"find\":\"x\",\"replace\":\"\"}"))),
            "db0107 catalog: explicit empty replace still allowed");
        // Documented defaults match appliers.
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityPowerPoint.cs");
        string wordLane = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityWordLane.cs");
        string ext = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        Check(engine.Contains("rtl=true|false (default true)") &&
              engine.Contains(
                  "requireBlankDocument=true|false (default false)"),
            "db0107 catalog: paragraph.write defaults documented");
        Check(engine.Contains("replace (required"),
            "db0107 catalog: find_replace replace documented");
        Check(ppt.Contains("direction=rtl|ltr|auto (default auto)"),
            "db0107 catalog: direction default auto documented");
        Check(ppt.Contains("default: visible iff text non-empty"),
            "db0107 catalog: slide.footer visible default documented");
        Check(ppt.Contains("default true when position given"),
            "db0107 catalog: chart.legend visible default documented");
        Check(ppt.Contains("trigger=click|with|after(optional, default after)"),
            "db0107 catalog: animation.set trigger default documented");
        Check(wordLane.Contains("language=fa|en (default fa)"),
            "db0107 catalog: template language default documented");
        Check(wordLane.Contains("alignment=start|justify|center|keep (default start)"),
            "db0107 catalog: selection.direction default documented");
        int partial = 0, at = 0;
        string all = engine + ext;
        while ((at = all.IndexOf("(at least one; omitted unchanged)",
                at, StringComparison.Ordinal)) >= 0)
        { partial++; at++; }
        Check(partial >= 12,
            "db0107 catalog: partial-apply entries say so",
            "sites=" + partial);
    }

    private static DatabaseSpec WideSpec(int textFields,
        int formulaFields)
    {
        var fields = new JArray();
        if (formulaFields > 0)
            fields.Add(new JObject { ["key"] = "n",
                ["label"] = "N", ["type"] = "number" });
        for (int i = 0; i < textFields; i++)
            fields.Add(new JObject { ["key"] = "t" + i,
                ["label"] = "T" + i, ["type"] = "text" });
        for (int i = 0; i < formulaFields; i++)
            fields.Add(new JObject { ["key"] = "f" + i,
                ["label"] = "F" + i, ["type"] = "formula",
                ["formula"] = "{n}*2" });
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(new JObject
        {
            ["title"] = "Wide", ["language"] = "en",
            ["entities"] = new JArray(new JObject
            {
                ["key"] = "e", ["sheet"] = "E", ["title"] = "E",
                ["fields"] = fields
            })
        }, errors = new List<string>());
        Check(spec != null, "db0107 wide: spec parses",
            string.Join(";", errors));
        return spec;
    }

    private static void DatabaseStages()
    {
        // Legal 13-16-field entity compiled to a format/fill
        // stage with >12 checks; SubmitCompiled then rejected
        // the whole build after confirmation.
        foreach (var spec in new[]
            { WideSpec(15, 0), WideSpec(0, 13) })
        {
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.All(st => st.Checks != null &&
                    st.Checks.Count >= 1 && st.Checks.Count <= 12),
                "db0107 wide: every stage within 12-check bound",
                string.Join(",", plan.Stages
                    .Where(st => st.Checks == null ||
                        st.Checks.Count > 12)
                    .Select(st => st.Id + ":" +
                        (st.Checks == null ? -1 : st.Checks.Count))));
            Check(plan.Stages.Select(st => st.Id)
                    .Distinct().Count() == plan.Stages.Count,
                "db0107 wide: chunked stage ids stay unique");
        }
    }

    private static void ErrorLiterals()
    {
        // Newer Excel errors were missing from IsErrorLiteral:
        // criteria "#SPILL!" counted error cells, not text.
        foreach (string error in new[]
            { "#SPILL!", "#CALC!", "#FIELD!", "#BLOCKED!",
              "#CONNECT!", "#UNKNOWN!" })
            Check(FormulaCatalog.CountIf("S", "A", 5, 20, error)
                    .Contains("SUMPRODUCT"),
                "db0107 errors: " + error + " criteria is exact text");
        // Aggregate keys: error-shaped key text must take the
        // exact twin, not SUMIFS criteria matching error cells.
        string twin = FormulaCatalog.ExactTwinCondition("$A5");
        Check(twin.Contains("#N/A") && twin.Contains("#SPILL!"),
            "db0107 errors: exact-twin condition covers error keys");
    }
}
