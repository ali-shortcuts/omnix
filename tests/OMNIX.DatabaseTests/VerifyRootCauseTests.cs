using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// v0.3 lane A: post-build verification root cause (real Excel
// 2026-12-29, shop 133 stages / fuel 240). Heading/table checks
// passed at creation, then failed every cumulative VerifyAll after
// the first fill-down expanded the ListObject over capacity rows
// (945/665 repeated records); the one-column lists heading could
// never merge; in-table formulas were rewritten by Excel to
// structured references (994 formula records). Expectations must
// derive from the actual spec/primitives built — any compositional
// database, not predetermined templates — so these tests compile a
// novel composed domain and a fully custom spec and assert the
// checks describe that spec, plus the checker semantics that make
// them stable after fill-down.
internal static class VerifyRootCauseTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        TableExpansionSemantics();
        HeadingFrameSemantics();
        FormulaEquivalence();
        DescribeBounds();
        NovelComposedDomainChecks();
        FullyCustomSpecChecks();
        ValidateCheckAllowExpansion();
    }

    private static void TableExpansionSemantics()
    {
        // Sample table A4:I8, fill-down expands it to capacity A4:I304.
        Check(OfficePostconditions.TableRangeMatches(
                "A4:I8", "A4:I304", true),
            "verify: expanded table matches with allowExpansion");
        Check(!OfficePostconditions.TableRangeMatches(
                "A4:I8", "A4:I304", false),
            "verify: expanded table still exact without allowExpansion");
        Check(OfficePostconditions.TableRangeMatches(
                "A4:I8", "$A$4:$I$8", true),
            "verify: anchored exact table matches");
        Check(!OfficePostconditions.TableRangeMatches(
                "A4:I8", "A4:J304", true),
            "verify: wider table never passes expansion");
        Check(!OfficePostconditions.TableRangeMatches(
                "A4:I8", "B4:I304", true),
            "verify: shifted table never passes expansion");
        Check(!OfficePostconditions.TableRangeMatches(
                "A4:I8", "A5:I304", true),
            "verify: lower table never passes expansion");
        Check(!OfficePostconditions.TableRangeMatches(
                "A4:I8", "A4:I7", true),
            "verify: shrunk table never passes expansion");
    }

    private static void HeadingFrameSemantics()
    {
        // One-column lists sheet: Excel cannot merge A1:A1.
        Check(OfficePostconditions.HeadingFrameMatches(
                "A1:A1", false, null),
            "verify: single-cell heading unmerged passes");
        Check(!OfficePostconditions.HeadingFrameMatches(
                "A1:I1", false, null),
            "verify: wide heading unmerged fails");
        Check(OfficePostconditions.HeadingFrameMatches(
                "A1:I1", true, "A1:I1"),
            "verify: wide heading merged exact passes");
        Check(!OfficePostconditions.HeadingFrameMatches(
                "A1:I1", true, "A1:H1"),
            "verify: heading merged narrower fails");
        Check(!OfficePostconditions.HeadingFrameMatches(
                "A1:A1", true, "A1:B1"),
            "verify: single-cell heading merged wider fails");
    }

    private static void FormulaEquivalence()
    {
        var headers = new List<string>
            { "کد فروش", "تعداد", "نرخ", "مجموع" };
        Check(OfficePostconditions.FormulasEqual(
                "=IF(COUNT($B5)=0,\"\",$B5*$C5)",
                "=IF(COUNT([@تعداد])=0,\"\",[@تعداد]*[@نرخ])",
                headers, 1, 5),
            "verify: structured-ref formula equals A1 plan");
        Check(OfficePostconditions.FormulasEqual(
                "=SUM('فروش'!$D$5:$D$304)",
                "=sum(فروش!D5:D304)", null, 1, 5),
            "verify: sheet quoting/anchors/case normalised");
        Check(OfficePostconditions.FormulasEqual(
                "=IF($B5=\"لغو\",0,$B5)",
                "=IF([@[تعداد]]=\"لغو\",0,[@[تعداد]])",
                headers, 1, 5),
            "verify: bracketed structured label equals A1 plan");
        Check(!OfficePostconditions.FormulasEqual(
                "=$B5*$C5", "=[@تعداد]*[@مجموع]", headers, 1, 5),
            "verify: different structured column still fails");
        Check(!OfficePostconditions.FormulasEqual(
                "=SUM(A5:A9)", "=SUM(A5:A10)", null, 1, 5),
            "verify: different range still fails");
        Check(!OfficePostconditions.FormulasEqual(
                "=IF(B5=\"a b\",1,0)", "=IF(B5=\"ab\",1,0)", null, 1, 5),
            "verify: string literal spacing preserved");
    }

    private static void DescribeBounds()
    {
        Eq("<blank>", OfficePostconditions.Describe(null),
            "verify: describe blank");
        string described = OfficePostconditions.Describe(
            new string('x', 500) + ";evil=1");
        Check(described.Length <= 180 && !described.Contains(";"),
            "verify: describe bounded and detail-safe", described);
    }

    // Every create stage's heading/table check must be derived from
    // the entity actually built: sheet, title, field labels/count,
    // sample rows — and must stay true after fill-down expansion.
    private static void AssertChecksDeriveFromSpec(
        DatabaseSpec spec, CompiledDatabasePlan plan, string at)
    {
        foreach (var entity in spec.Entities)
        {
            var stage = plan.Stages.FirstOrDefault(
                s => s.Id == "db-create-" + entity.Key);
            Check(stage != null, at + entity.Key + " create stage exists");
            if (stage == null) continue;
            string lastCol = DatabaseCompiler.ColumnLetter(
                entity.Fields.Count);
            int tableRows = Math.Max(1, entity.Rows.Count);
            var heading = stage.Checks.OfType<JObject>()
                .FirstOrDefault(c => (string)c["kind"] == "heading");
            var table = stage.Checks.OfType<JObject>()
                .FirstOrDefault(c => (string)c["kind"] == "table");
            Check(heading != null && table != null,
                at + entity.Key + " heading+table checks present");
            if (heading == null || table == null) continue;
            Eq(entity.Sheet, (string)heading["sheet"],
                at + entity.Key + " heading sheet from spec");
            Eq(entity.Title, (string)heading["text"],
                at + entity.Key + " heading text from spec title");
            Eq("A1:" + lastCol + "1", (string)heading["address"],
                at + entity.Key + " heading width from field count");
            Eq(true, (bool)heading["allowExpansion"],
                at + entity.Key + " heading allows table expansion");
            Eq(entity.Sheet, (string)table["sheet"],
                at + entity.Key + " table sheet from spec");
            Eq("A4:" + lastCol + (4 + tableRows),
                (string)table["address"],
                at + entity.Key + " table range from spec");
            Eq(true, (bool)table["allowExpansion"],
                at + entity.Key + " table allows expansion");
            var headers = ((JArray)table["headers"])
                .Select(h => (string)h).ToList();
            Check(headers.SequenceEqual(
                    entity.Fields.Select(f => f.Label)),
                at + entity.Key + " table headers from spec labels",
                string.Join(",", headers));
            // After fill-down the ListObject covers capacity rows:
            // the same check must still match that actual range.
            string expanded = "A4:" + lastCol +
                (4 + Math.Max(tableRows, spec.Capacity));
            Check(OfficePostconditions.TableRangeMatches(
                    (string)table["address"], expanded, true),
                at + entity.Key + " check stable after fill expansion");
            Check(OfficePostconditions.HeadingFrameMatches(
                    (string)heading["address"],
                    entity.Fields.Count > 1,
                    entity.Fields.Count > 1
                        ? (string)heading["address"] : null),
                at + entity.Key + " heading frame stable");
        }
    }

    private static void NovelComposedDomainChecks()
    {
        // Novel domain, no template: composed from primitives, with
        // a model-added field so expectations cannot come from a
        // predetermined template shape.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"خیاطی\",\"language\":\"fa\",\"entities\":[" +
            "{\"primitive\":\"customer\"}," +
            "{\"primitive\":\"order\",\"fields\":[" +
            "{\"key\":\"fabric\",\"label\":\"نوع پارچه\",\"type\":\"text\"}," +
            "{\"key\":\"measure\",\"label\":\"اندازه و مدل\",\"type\":\"text\"}]}]}",
            out errors);
        Check(spec != null, "verify-novel: composed spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        AssertChecksDeriveFromSpec(spec, plan, "verify-novel: ");
        var order = spec.Entity("order");
        Check(order != null &&
              order.Fields.Any(f => f.Key == "fabric"),
            "verify-novel: model-added field in built entity");
    }

    private static void FullyCustomSpecChecks()
    {
        // No primitives at all: invented entity/fields, including a
        // one-field entity (single-column heading) and a choice
        // field whose lists sheet is one column wide.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"زنبورداری\",\"language\":\"fa\",\"capacity\":80," +
            "\"entities\":[" +
            "{\"key\":\"hive\",\"sheet\":\"کندوها\",\"title\":\"فهرست کندوها\"," +
            "\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"کد کندو\",\"type\":\"id\"}," +
            "{\"key\":\"queen\",\"label\":\"ملکه\",\"type\":\"choice\"," +
            "\"choices\":[\"جوان\",\"پیر\"]}," +
            "{\"key\":\"frames\",\"label\":\"قاب\",\"type\":\"number\"}," +
            "{\"key\":\"honey\",\"label\":\"عسل (کیلو)\",\"type\":\"number\"}," +
            "{\"key\":\"per_frame\",\"label\":\"عسل هر قاب\",\"type\":\"formula\"," +
            "\"formula\":\"{honey}/{frames}\"}],\"rows\":[" +
            "{\"queen\":\"جوان\",\"frames\":10,\"honey\":25}]}," +
            "{\"key\":\"note\",\"sheet\":\"یادداشت\",\"title\":\"یادداشت\"," +
            "\"fields\":[{\"key\":\"text\",\"label\":\"متن\",\"type\":\"text\"}]," +
            "\"rows\":[{\"text\":\"نمونه\"}]}]}",
            out errors);
        Check(spec != null, "verify-custom: invented spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        AssertChecksDeriveFromSpec(spec, plan, "verify-custom: ");
        var lists = plan.Stages.FirstOrDefault(s => s.Id == "db-lists");
        if (lists != null)
        {
            var heading = lists.Checks.OfType<JObject>()
                .FirstOrDefault(c => (string)c["kind"] == "heading");
            Check(heading != null &&
                  OfficePostconditions.HeadingFrameMatches(
                      (string)heading["address"],
                      (string)heading["address"] != "A1:A1",
                      (string)heading["address"] != "A1:A1"
                          ? (string)heading["address"] : null),
                "verify-custom: lists heading frame matches its width",
                heading == null ? "no heading" : (string)heading["address"]);
        }
    }

    private static void ValidateCheckAllowExpansion()
    {
        bool ok = true;
        try
        {
            ExecutionPlan.ValidateCheck(new JObject
            {
                ["kind"] = "table", ["sheet"] = "s",
                ["address"] = "A4:B8", ["allowExpansion"] = true
            }, HostType.Excel);
        }
        catch { ok = false; }
        Check(ok, "verify: allowExpansion boolean accepted");
        bool rejected = false;
        try
        {
            ExecutionPlan.ValidateCheck(new JObject
            {
                ["kind"] = "formula", ["sheet"] = "s",
                ["address"] = "A5", ["formula"] = "=1", ["value"] = 1,
                ["allowExpansion"] = true
            }, HostType.Excel);
        }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "verify: allowExpansion rejected on formula check");
    }
}
