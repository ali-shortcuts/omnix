using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base b1291d9, cycle
// 2026-12-24 07:07 Kabul): composite name+unit snapshot/autoFrom,
// validation.date Jan/Feb 1900 serial, Jalali helper visibility
// totals tiers dropped at the 160-stage cap.
internal static class BughuntDb0707Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string Source(string rel)
    {
        string root = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && root != null; i++)
        {
            string path = Path.Combine(root, rel);
            if (File.Exists(path)) return File.ReadAllText(path);
            root = Path.GetDirectoryName(root);
        }
        return "";
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        CompositeSnapshot();
        CompositeAutoFrom();
        JalaliHelperHidden();
        ValidationDateSerial();
        TotalsSurviveStageCap();
        PptPartialMargins();
        TemplateCompositeOptIn();
    }

    private const string Goods =
        "\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\",\"required\":true}," +
        "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}," +
        "{\"key\":\"sell_price\",\"label\":\"نرخ فروش (افغانی)\",\"type\":\"money\"}]," +
        "\"rows\":[{\"name\":\"برنج\",\"unit\":\"سیر\",\"sell_price\":1600}," +
        "{\"name\":\"برنج\",\"unit\":\"کیلو\",\"sell_price\":120}]";

    private static void CompositeSnapshot()
    {
        // Same جنس in two units is two catalogue rows; a کیلو sale must
        // snapshot the کیلو rate (120), never the first name match (سیر
        // 1600). Previously alsoMatchField was a loud reject.
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" + Goods + "}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی)\",\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\",\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\",\"formula\":\"{qty}*{unit_price}\",\"total\":true}]," +
            "\"rows\":[{\"good\":\"برنج\",\"unit\":\"کیلو\",\"qty\":2}," +
            "{\"good\":\"برنج\",\"unit\":\"سیر\",\"qty\":1}]}]}",
            "bughunt-db0707: composite name+unit snapshot spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        Check(Convert.ToDouble(sales.Rows[0]["unit_price"]) == 120,
            "bughunt-db0707: کیلو sale snapshots کیلو rate 120",
            Convert.ToString(sales.Rows[0]["unit_price"]));
        Check(Convert.ToDouble(sales.Rows[1]["unit_price"]) == 1600,
            "bughunt-db0707: سیر sale snapshots سیر rate 1600",
            Convert.ToString(sales.Rows[1]["unit_price"]));
        var plan = DatabaseCompiler.Compile(spec);
        string args = string.Join(" ", plan.Stages.Select(
            s => s.Args.ToString(Newtonsoft.Json.Formatting.None)));
        Check(args.Contains("MATCH(1,INDEX(("),
            "bughunt-db0707: نرخ فعلی helper matches name AND unit");
        // Half a composite key is a repair hint, never a silent
        // single-field match.
        List<string> errors;
        var half = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" + Goods + "}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی)\",\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"alsoMatchField\":\"unit\",\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"good\":\"برنج\"}]}]}", out errors);
        Check(half == null && errors.Any(e => e.Contains("alsoSelfField")),
            "bughunt-db0707: half composite snapshot key rejected",
            string.Join("; ", errors));
        // Exact composite duplicate in the catalogue still rejects.
        var dup = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" +
            Goods.Replace(
                "{\"name\":\"برنج\",\"unit\":\"کیلو\",\"sell_price\":120}",
                "{\"name\":\"برنج\",\"unit\":\"سیر\",\"sell_price\":120}") +
            "}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی)\",\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\",\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"good\":\"برنج\",\"unit\":\"سیر\"}]}]}", out errors);
        Check(dup == null && errors.Any(e => e.Contains("duplicate")),
            "bughunt-db0707: exact name+unit duplicate rejected",
            string.Join("; ", errors));
    }

    private static void CompositeAutoFrom()
    {
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" + Goods + "}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"سیر\",\"کیلو\"]}," +
            "{\"key\":\"shown_price\",\"label\":\"نرخ نمایشی (افغانی)\",\"type\":\"money\",\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\",\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"good\":\"برنج\",\"unit\":\"کیلو\"}]}]}",
            "bughunt-db0707: composite autoFrom spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales");
        double value;
        bool ok = DatabaseCompiler.TryEvaluateFormula(spec, sales,
            sales.Field("shown_price"), sales.Rows[0], out value);
        Check(ok && value == 120,
            "bughunt-db0707: composite autoFrom evaluates کیلو price",
            ok ? value.ToString() : "not evaluable");
        string formula = DatabaseCompiler.FormulaFor(spec, sales,
            sales.Field("shown_price"), 5, 204);
        Check(formula.Contains("MATCH(1,INDEX(("),
            "bughunt-db0707: composite autoFrom formula matches both keys",
            formula);
    }

    private static void JalaliHelperHidden()
    {
        // The Jalali check helper is machinery, not data: it sat
        // visible beside the table (TRUE/FALSE column in print).
        // One hide stage per entity covering every helper column.
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"docs\",\"sheet\":\"اسناد\",\"title\":\"اسناد\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"doc_date\",\"label\":\"تاریخ سند\",\"type\":\"jalali-date\"}," +
            "{\"key\":\"due_date\",\"label\":\"تاریخ سررسید\",\"type\":\"jalali-date\"}]," +
            "\"rows\":[{\"name\":\"مکتوب\",\"doc_date\":\"1403/07/15\",\"due_date\":\"1403/08/01\"}]}]}",
            "bughunt-db0707: two-jalali spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        // Union with v02-final: the compact <=255 Jalali rule needs
        // no helper column at all, so nothing TRUE/FALSE sits beside
        // the table and no hide stage is emitted (stronger than
        // hiding the helper). Pin that contract instead.
        var hides = plan.Stages.Where(s =>
            s.Tool == "execute_office_capability" &&
            (string)s.Args["capability"] == "range.hide_columns").ToList();
        Check(hides.Count == 0,
            "bughunt-db0707: no jalali helper column to hide (compact rule)",
            hides.Count + " hide stages");
        Check(!plan.Stages.Any(s =>
                s.Id.StartsWith("db-jalali-check-") ||
                s.Id.StartsWith("db-jalali-fill-") ||
                s.Id.StartsWith("db-jalali-hide-")),
            "bughunt-db0707: no jalali helper stages");
        var jalaliValidations = plan.Stages
            .Where(s => s.Tool == "execute_office_capability" &&
                (string)s.Args["capability"] == "validation.batch" &&
                s.Args["args"]["items"] is JArray)
            .SelectMany(s => ((JArray)s.Args["args"]["items"])
                .OfType<JObject>())
            .Where(item => (string)item["capability"] ==
                "validation.custom_formula" &&
                item["formula"] != null).ToList();
        Check(jalaliValidations.Count == 2 &&
              jalaliValidations.All(item =>
                  ((string)item["formula"]).Length <= 255),
            "bughunt-db0707: jalali validation formula fits 255 cap",
            jalaliValidations.Count + " custom-formula items");
        // Preview validation parity for the capability itself.
        bool valid = true;
        try
        {
            ExcelCapabilityPlan.ValidateFeatureArgs("range.hide_columns",
                new JObject { ["sheet"] = "اسناد", ["address"] = "E5:F5",
                              ["hidden"] = true });
        }
        catch { valid = false; }
        Check(valid, "bughunt-db0707: hide_columns args validate");
        bool rejected = false;
        try
        {
            ExcelCapabilityPlan.ValidateFeatureArgs("range.hide_columns",
                new JObject { ["sheet"] = "اسناد", ["address"] = "E:E" });
        }
        catch (ArgumentException) { rejected = true; }
        Check(rejected,
            "bughunt-db0707: hide_columns whole-column address refused at preview");
    }

    private static void ValidationDateSerial()
    {
        // Excel serial 1 = 1900-01-01, 59 = 1900-02-28, 61 =
        // 1900-03-01 (fake 1900-02-29 at 60). DateTime.ToOADate is
        // one higher through Jan/Feb 1900, so validation.date bounds
        // there shifted a day (max 1900-02-28 became the fake day).
        Check(ExcelCapabilityPlan.ExcelSerial(new DateTime(1900, 1, 1)) == 1,
            "bughunt-db0707: Excel serial 1900-01-01 = 1");
        Check(ExcelCapabilityPlan.ExcelSerial(new DateTime(1900, 2, 28)) == 59,
            "bughunt-db0707: Excel serial 1900-02-28 = 59");
        Check(ExcelCapabilityPlan.ExcelSerial(new DateTime(1900, 3, 1)) == 61,
            "bughunt-db0707: Excel serial 1900-03-01 = 61");
        Check(ExcelCapabilityPlan.ExcelSerial(new DateTime(2024, 10, 6)) ==
              new DateTime(2024, 10, 6).ToOADate(),
            "bughunt-db0707: modern Excel serial unchanged");
        string apply = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(apply.Contains("ExcelSerial") && !apply.Contains(".ToOADate()"),
            "bughunt-db0707: validation.date apply uses Excel serial");
        string adapter = Source(
            "src/OMNIX.Core/Context/ExcelHostAdapter.cs");
        Check(!adapter.Contains(".ToOADate()"),
            "bughunt-db0707: journal DateTime snapshot uses Excel serial");
    }

    private static void PptPartialMargins()
    {
        // text.margins {left:20} used to reset right/top/bottom to
        // the 7.2/3.6 defaults: the approved footprint was one
        // margin, the applied footprint was four.
        var args = new JObject { ["left"] = 20 };
        var fields = PowerPointFidelity.ShapeChangedFields(
            "text.margins", args);
        Check(fields.Contains("MarginLeft") &&
              !fields.Contains("MarginRight") &&
              !fields.Contains("MarginTop") &&
              !fields.Contains("MarginBottom"),
            "bughunt-db0707: partial text.margins changes one field",
            string.Join(",", fields));
        var before = new JournalPptShapeState
        {
            MarginLeft = 7.2, MarginRight = 30,
            MarginTop = 12, MarginBottom = 12
        };
        var after = PowerPointFidelity.ExpectedShapeAfter(
            before, "text.margins", args);
        Check(after.MarginLeft == 20 && after.MarginRight == 30 &&
              after.MarginTop == 12 && after.MarginBottom == 12,
            "bughunt-db0707: partial text.margins keeps other margins");
        string apply = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(apply.Contains("Partial text.margins"),
            "bughunt-db0707: text.margins apply is partial");
    }

    private static void TemplateCompositeOptIn()
    {
        // The shipped grocery/pharmacy templates must opt in: their
        // stock aggregate already matched name+unit while the نرخ
        // فعلی helper matched name only.
        foreach (string name in new[] { "grocery", "pharmacy" })
        {
            List<string> errors;
            var spec = DatabaseTemplates.Load(name, new JObject(), out errors);
            Check(spec != null, "bughunt-db0707: opt-in template loads " + name,
                string.Join("; ", errors));
            if (spec == null) continue;
            var rate = spec.Entity("sales").Field("unit_price");
            Check(rate.SnapshotAlsoMatchField == "unit" &&
                  rate.SnapshotAlsoSelfField == "unit",
                "bughunt-db0707: " + name + " snapshot matches name+unit");
            string args = string.Join(" ", DatabaseCompiler.Compile(spec)
                .Stages.Select(st => st.Args.ToString(
                    Newtonsoft.Json.Formatting.None)));
            Check(args.Contains("MATCH(1,INDEX(("),
                "bughunt-db0707: " + name + " helper formula is composite");
        }
        // Fuel base+all totals measured 225 stages at HEAD: the cap
        // must fit totals, not just some of them.
        Check(DatabaseCompiler.MaxCompiledStages >= 240,
            "bughunt-db0707: stage cap fits fuel totals");
    }

    private static void TotalsSurviveStageCap()
    {
        // Every shipped template entity with total fields must keep
        // its totals formulas inside the 160-stage bound; a whole
        // per-sheet totals tier that missed the cap by a few stages
        // used to vanish while cosmetic tiers landed.
        foreach (string name in new[] { "fuel_station", "grocery", "pharmacy" })
        {
            List<string> errors;
            var spec = DatabaseTemplates.Load(name, new JObject(), out errors);
            Check(spec != null, "bughunt-db0707: template loads " + name,
                string.Join("; ", errors));
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
                "bughunt-db0707: " + name + " within stage bound",
                plan.Stages.Count + " stages");
            foreach (var entity in spec.Entities)
            {
                if (!entity.Fields.Any(f => f.Total && f.IsNumeric))
                    continue;
                bool hasTotals = plan.Stages.Any(s =>
                    s.Id.StartsWith("ds-totals-") &&
                    s.Tool == "insert_formula" &&
                    (string)s.Args["sheet"] == entity.Sheet);
                Check(hasTotals,
                    "bughunt-db0707: " + name + " totals survive for " +
                    entity.Key,
                    plan.Stages.Count + " stages; totals stages: " +
                    string.Join(",", plan.Stages
                        .Where(s => s.Id.StartsWith("ds-totals-"))
                        .Select(s => s.Id)) + " | prefixes: " +
                    string.Join(",", plan.Stages
                        .GroupBy(s => s.Id.Split('-')[0] + "-" +
                            (s.Id.Split('-').Length > 1
                                ? s.Id.Split('-')[1] : ""))
                        .Select(g => g.Key + "=" + g.Count())));
            }
        }
    }
}
