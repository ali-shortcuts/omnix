using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Database/Excel/Word/PPT bug-hunt regressions (base 1c8f01c, cycle
// 2026-12-24 01:37 Kabul): leave remaining mixed years, fuel tank/meter
// stock was hand-typed, IMEI stock was model-level, gold sale status
// was manual-only, typed Jalali dates were free text, مثقال had no
// conversion, camelCase weak-model keys were rejected.
internal static class BughuntDb0137Tests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDb0137Tests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
    }

    private static DatabaseSpec Load(string name)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, new JObject(), out errors, TemplateReader);
        Check(spec != null, "bughunt-db0137: template loads " + name,
            string.Join("; ", errors));
        return spec;
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static double Eval(DatabaseSpec spec, string entityKey,
        string fieldKey, int row)
    {
        var entity = spec.Entity(entityKey);
        double value;
        bool ok = DatabaseCompiler.TryEvaluateFormula(
            spec, entity, entity.Field(fieldKey), entity.Rows[row], out value);
        Check(ok, "bughunt-db0137: eval " + entityKey + "." + fieldKey + "[" + row + "]");
        return ok ? value : double.NaN;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        CamelCaseKeys();
        LeaveYears();
        FuelDerived();
        MobilePerDevice();
        GoldStatusAndMithqal();
        TypedJalaliValidation();
        PharmacyUnits();
        GuardCf();
        JournalEvidenceKinds();
        SummaryCheckValues();
        DebtAndDetection();
        WordPptJournalGuards();
    }

    // ---- 1. camelCase / PascalCase / kebab keys normalize everywhere ----
    private static void CamelCaseKeys()
    {
        Check(DatabaseSpecParser.NormalizeKey("unitPrice") == "unit_price" &&
              DatabaseSpecParser.NormalizeKey("IMEIValue") == "imei_value" &&
              DatabaseSpecParser.NormalizeKey("gov-payroll") == "gov_payroll" &&
              DatabaseSpecParser.NormalizeKey("already_snake") == "already_snake",
            "bughunt-db0137: NormalizeKey shapes");
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"salesRows\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"unitPrice\",\"label\":\"نرخ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"totalAmount\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}×{unitPrice}\",\"total\":true}]," +
            "\"rows\":[{\"qty\":2,\"unitPrice\":450}]}]," +
            "\"summary\":{\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"مجموع\",\"entity\":\"salesRows\",\"field\":\"totalAmount\"," +
            "\"aggregate\":\"sum\"}]}}",
            "bughunt-db0137: camelCase spec parses");
        if (spec == null) return;
        var sales = spec.Entity("sales_rows");
        Check(sales != null && sales.Field("unit_price") != null &&
              sales.Field("total_amount") != null,
            "bughunt-db0137: camelCase definitions normalized");
        Check(sales.Rows[0]["unit_price"] != null &&
              (long)sales.Rows[0]["unit_price"] == 450,
            "bughunt-db0137: camelCase row keys normalized",
            sales.Rows[0].ToString());
        Check(Math.Abs(Eval(spec, "sales_rows", "total_amount", 0) - 900) < 0.001,
            "bughunt-db0137: camelCase formula placeholder resolves");
        Check(spec.Summary.Metrics.Any(m =>
                m.Entity == "sales_rows" && m.Field == "total_amount"),
            "bughunt-db0137: camelCase summary refs normalized");
        // Collision after normalization is an error, never silent merge.
        List<string> errors;
        var clash = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[{\"key\":\"s\"," +
            "\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"unitPrice\",\"label\":\"الف\",\"type\":\"money\"}," +
            "{\"key\":\"unit_price\",\"label\":\"ب\",\"type\":\"money\"}],\"rows\":[]}]}",
            out errors);
        Check(clash == null && errors.Any(e => e.Contains("duplicate field key")),
            "bughunt-db0137: normalized key collision rejected",
            string.Join("; ", errors));
        // Unicode minus in a weak-model formula.
        var minus = Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[{\"key\":\"s\"," +
            "\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"paid\",\"label\":\"پرداخت (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"balance\",\"label\":\"باقی (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{total}−{paid}\"}],\"rows\":[{\"total\":100,\"paid\":30}]}]}",
            "bughunt-db0137: unicode-minus spec parses");
        if (minus != null)
            Check(Math.Abs(Eval(minus, "s", "balance", 0) - 70) < 0.001,
                "bughunt-db0137: unicode minus normalized");
    }

    // ---- 2. leave remaining is per employee + type + YEAR ----
    private static void LeaveYears()
    {
        var spec = Parse(
            "{\"title\":\"رخصتی\",\"language\":\"fa\"," +
            "\"compose\":[\"gov_employee\",\"leave\"]}",
            "bughunt-db0137: leave compose parses");
        if (spec == null) return;
        var leave = spec.Entities.FirstOrDefault(e => e.Field("remaining") != null);
        Check(leave != null && leave.Field("year") != null,
            "bughunt-db0137: leave has year field");
        if (leave == null) return;
        var term = leave.Field("remaining").AggregateTerms[0];
        Check(term.Also2MatchField == "year" && term.Also2SelfField == "year",
            "bughunt-db0137: remaining matches year dimension");
        Check(term.ExcludeValues != null && term.ExcludeValues.Contains(""),
            "bughunt-db0137: blank approved excluded from remaining");
        string formula = DatabaseCompiler.FormulaFor(
            spec, leave, leave.Field("remaining"), 5, 304);
        string yearCol = DatabaseCompiler.ColumnLetter(leave.FieldIndex("year") + 1);
        Check(formula.Contains("$" + yearCol + "5"),
            "bughunt-db0137: remaining formula carries year criteria", formula);
        // 1403 approved 20 days must not eat the 1404 entitlement;
        // blank-approved and pending rows deduct nothing.
        leave.Rows.Clear();
        leave.Rows.Add(new JObject
        {
            ["employee"] = "احمد", ["leave_type"] = "تفریحی", ["year"] = 1403,
            ["days"] = 20, ["entitlement"] = 20, ["approved"] = "منظور"
        });
        leave.Rows.Add(new JObject
        {
            ["employee"] = "احمد", ["leave_type"] = "تفریحی", ["year"] = 1404,
            ["days"] = 5, ["entitlement"] = 20, ["approved"] = "منظور"
        });
        leave.Rows.Add(new JObject
        {
            ["employee"] = "احمد", ["leave_type"] = "تفریحی", ["year"] = 1404,
            ["days"] = 3, ["entitlement"] = 20
        });
        leave.Rows.Add(new JObject
        {
            ["employee"] = "احمد", ["leave_type"] = "تفریحی", ["year"] = 1404,
            ["days"] = 2, ["entitlement"] = 20, ["approved"] = "در انتظار"
        });
        Check(Math.Abs(Eval(spec, leave.Key, "remaining", 1) - 15) < 0.001,
            "bughunt-db0137: 1404 remaining ignores 1403/blank/pending");
        // Unknown also2 field is a validation error.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"leave\",\"sheet\":\"رخصتی\",\"title\":\"رخصتی\",\"fields\":[" +
            "{\"key\":\"employee\",\"label\":\"کارمند\",\"type\":\"text\"}," +
            "{\"key\":\"days\",\"label\":\"روز\",\"type\":\"number\"}," +
            "{\"key\":\"entitlement\",\"label\":\"استحقاق\",\"type\":\"number\"}," +
            "{\"key\":\"remaining\",\"label\":\"مانده\",\"type\":\"formula\",\"aggregate\":" +
            "{\"baseField\":\"entitlement\",\"selfMatchField\":\"employee\",\"terms\":[" +
            "{\"entity\":\"leave\",\"matchField\":\"employee\",\"valueField\":\"days\"," +
            "\"sign\":-1,\"also2MatchField\":\"year\",\"also2SelfField\":\"nope\"}]}}]," +
            "\"rows\":[]}]}", out errors);
        Check(bad == null && errors.Any(e => e.Contains("also2")),
            "bughunt-db0137: unknown also2SelfField rejected",
            string.Join("; ", errors));
    }

    // ---- 3. fuel tank/meter stock derived, samples reconcile ----
    private static void FuelDerived()
    {
        var fuel = Load("fuel_station");
        if (fuel == null) return;
        var tanks = fuel.Entity("tanks");
        Check(tanks.Field("received").IsAggregate &&
              tanks.Field("sold").IsAggregate,
            "bughunt-db0137: tank received/sold are derived aggregates");
        Check(Math.Abs(Eval(fuel, "tanks", "received", 0) - 5000) < 0.001,
            "bughunt-db0137: petrol received = purchases qty");
        Check(Math.Abs(Eval(fuel, "tanks", "sold", 0) - 370) < 0.001,
            "bughunt-db0137: petrol sold = daily 350 + credit 20");
        Check(Math.Abs(Eval(fuel, "tanks", "book_stock", 0) - 5630) < 0.001,
            "bughunt-db0137: petrol book stock reconciles");
        Check(Math.Abs(Eval(fuel, "tanks", "variance", 0) - (-50)) < 0.001,
            "bughunt-db0137: petrol dip variance -50");
        Check(Math.Abs(Eval(fuel, "tanks", "book_stock", 1) - 7670) < 0.001,
            "bughunt-db0137: diesel book stock reconciles");
        var pumps = fuel.Entity("pumps");
        Check(pumps.Field("sales_qty") != null &&
              pumps.Field("sales_qty").IsAggregate &&
              pumps.Field("meter_variance") != null,
            "bughunt-db0137: pump sales aggregate + meter variance");
        Check(Math.Abs(Eval(fuel, "pumps", "sales_qty", 0) - 370) < 0.001 &&
              Math.Abs(Eval(fuel, "pumps", "meter_variance", 0)) < 0.001,
            "bughunt-db0137: pump meter reconciles with daily sales");
        Check(tanks.Field("capacity").Label.Contains("لیتر/کیلو"),
            "bughunt-db0137: tank capacity label covers کیلو gas");
    }

    // ---- 4. IMEI stock is per-device ----
    private static void MobilePerDevice()
    {
        var mobile = Load("mobile_shop");
        if (mobile == null) return;
        var phones = mobile.Entity("phones");
        var stock = phones.Field("stock");
        Check(stock.AggregateSelfMatchField == "imei" &&
              stock.AggregateTerms.All(t => t.Entity == "sales" &&
                                            t.MatchField == "imei"),
            "bughunt-db0137: phone stock matches IMEI, not model");
        Check(phones.Rows.All(r => (long)r["opening_stock"] == 1),
            "bughunt-db0137: one device per IMEI row in samples");
        Check(Math.Abs(Eval(mobile, "phones", "stock", 0)) < 0.001 &&
              Math.Abs(Eval(mobile, "phones", "stock", 1)) < 0.001 &&
              Math.Abs(Eval(mobile, "phones", "stock", 2) - 1) < 0.001,
            "bughunt-db0137: sold IMEIs 0, unsold IMEI 1");
    }

    // ---- 5. gold sale status + مثقال conversion ----
    private static void GoldStatusAndMithqal()
    {
        var gold = Load("gold_shop");
        if (gold == null) return;
        var items = gold.Entity("items");
        Check(items.Field("sale_count") != null &&
              items.Field("sale_count").IsAggregate,
            "bughunt-db0137: gold item sale_count derived");
        Check(Math.Abs(Eval(gold, "items", "sale_count", 0) - 1) < 0.001 &&
              Math.Abs(Eval(gold, "items", "sale_count", 2)) < 0.001,
            "bughunt-db0137: sold ring counts 1, unsold bar 0");
        Check(items.Rows[0]["status"].ToString() == "فروخته‌شده" &&
              items.Rows[2]["status"].ToString() == "موجود",
            "bughunt-db0137: gold sample status agrees with sales");
        var plan = DatabaseCompiler.Compile(gold);
        Check(plan.Stages.Any(s => s.Id.Contains("status-mismatch")),
            "bughunt-db0137: status/sale mismatch CF stage",
            string.Join(",", plan.Stages.Select(s => s.Id)));
        // مثقال helpers: 5g = 1.0851 mithqal; 4000/g = 18432/mithqal.
        Check(items.Field("net_mithqal") != null &&
              gold.Entity("sales").Field("rate_per_mithqal") != null &&
              gold.Entity("purchases").Field("weight_mithqal") != null,
            "bughunt-db0137: mithqal helper fields present");
        Check(Math.Abs(Eval(gold, "sales", "rate_per_mithqal", 0) - 18432) < 0.01,
            "bughunt-db0137: rate per mithqal = gram rate x 4.608");
        Check(Math.Abs(Eval(gold, "sales", "net_mithqal", 0) - 5.0 / 4.608) < 0.001,
            "bughunt-db0137: net mithqal = grams / 4.608");
        Check(items.Field("net_mithqal").Label.Contains("۴٫۶۰۸"),
            "bughunt-db0137: mithqal constant labelled on heading");
    }

    // ---- 6. typed Jalali validation stage ----
    private static void TypedJalaliValidation()
    {
        var grocery = Load("grocery");
        if (grocery == null) return;
        var plan = DatabaseCompiler.Compile(grocery);
        var stage = plan.Stages.FirstOrDefault(
            s => s.Id == "db-validate-sales-date");
        Check(stage != null, "bughunt-db0137: jalali validation stage exists",
            string.Join(",", plan.Stages.Select(s => s.Id)));
        if (stage == null) return;
        string args = stage.Args.ToString();
        // Digit-exact TEXT round-trip (db0337) supersedes the LEN
        // shape pin; year floor stays, upper bound is the droppable
        // term when the 255-char validation cap requires it.
        Check(args.Contains("validation.custom_formula") &&
              args.Contains("TEXT(--SUBSTITUTE(") &&
              args.Contains("1200") &&
              !args.Contains("SEARCH("),
            "bughunt-db0137: jalali custom-formula pins shape/year", args);
    }

    // ---- 7. pharmacy unit dimension ----
    private static void PharmacyUnits()
    {
        var pharmacy = Load("pharmacy");
        if (pharmacy == null) return;
        Check(pharmacy.Entity("sales").Field("unit") != null &&
              pharmacy.Entity("purchases").Field("unit") != null,
            "bughunt-db0137: pharmacy movements carry unit");
        var stock = pharmacy.Entity("medicines").Field("stock");
        Check(stock.AggregateTerms.All(t => t.AlsoMatchField == "unit" &&
                                            t.AlsoSelfField == "unit"),
            "bughunt-db0137: pharmacy stock locks unit");
        Check(Math.Abs(Eval(pharmacy, "medicines", "stock", 0) - 200) < 0.001,
            "bughunt-db0137: paracetamol stock 102+100-2 پته");
    }

    // ---- 8. negative-stock guard CF ----
    private static void GuardCf()
    {
        var grocery = Load("grocery");
        if (grocery == null) return;
        var plan = DatabaseCompiler.Compile(grocery);
        Check(plan.Stages.Any(s => s.Id.Contains("ds-negative")),
            "bughunt-db0137: negative stock CF stage",
            string.Join(",", plan.Stages.Select(s => s.Id)));
    }

    // ---- 9. journal kinds present on this base; evidence honesty ----
    private static void JournalEvidenceKinds()
    {
        var kinds = Enum.GetValues(typeof(JournalRevertKind))
            .Cast<JournalRevertKind>().Select(k => (int)k).ToArray();
        Check(kinds.Max() == 15 && kinds.Length == 16,
            "bughunt-db0137: journal kinds 0..15 (13 = ExcelShapeText, 14 = PowerPointSlideMove, 15 = WordBookmark)",
            string.Join(",", kinds));
        // Evidence-only: no snapshot / truncated / incomplete payload
        // must never claim reversible.
        Check(!new JournalEntry().Reversible,
            "bughunt-db0137: entry without snapshot not reversible");
        var truncated = new JournalEntry
        {
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange, Sheet = "فروش",
                Truncated = true,
                Cells = new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot { Row = 1, Col = 1, Kind = "empty" }
                }
            }
        };
        Check(!truncated.Reversible,
            "bughunt-db0137: truncated snapshot evidence-only");
        var unknown = new JournalEntry
        {
            Snapshot = new JournalSnapshot { Kind = (JournalRevertKind)99 }
        };
        Check(!unknown.Reversible,
            "bughunt-db0137: unknown kind 99 not reversible (not faked)");
    }

    // ---- 10. summary formula checks carry expected values (P0) ----
    private static void SummaryCheckValues()
    {
        foreach (string name in new[]
                 { "grocery", "fuel_station", "gold_shop", "mobile_shop" })
        {
            var spec = Load(name);
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
            Check(summary != null && summary.Checks != null &&
                  summary.Checks.Where(c => (string)c["kind"] == "formula")
                      .All(c => c["value"] != null),
                "bughunt-db0137: " + name + " summary checks carry value");
            // ExecutionPlan.ValidateCheck rejects formula/cell_value
            // checks without "value" at SubmitCompiled, killing the
            // build after confirmation: no compiled check may lack it.
            var badCheck = plan.Stages
                .SelectMany(stage => (stage.Checks ?? new JArray())
                    .Select(c => stage.Id + ":" + (string)c["kind"]))
                .FirstOrDefault(x => false);
            bool allValid = plan.Stages.All(stage =>
                (stage.Checks ?? new JArray()).All(c =>
                    ((string)c["kind"] != "formula" &&
                     (string)c["kind"] != "cell_value") ||
                    c["value"] != null));
            Check(allValid && badCheck == null,
                "bughunt-db0137: " + name + " all checks carry value");
        }
        // Expected value honours cancelled exclusion.
        var spec2 = Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[{\"key\":\"sales\"," +
            "\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"},{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"لغو\"]}]," +
            "\"rows\":[{\"name\":\"الف\",\"total\":100,\"status\":\"تکمیل\"},{\"name\":\"ب\",\"total\":50,\"status\":\"لغو\"}]}]}",
            "bughunt-db0137: summary-value spec parses");
        if (spec2 != null)
        {
            var plan = DatabaseCompiler.Compile(spec2);
            var summary = plan.Stages.First(s => s.Id == "db-summary");
            Check(summary.Checks.Any(c => (string)c["kind"] == "formula" &&
                    c["value"] != null &&
                    Math.Abs(Convert.ToDouble(c["value"]) - 100) < 0.001),
                "bughunt-db0137: summary expected value excludes لغو",
                summary.Checks.ToString());
        }
    }

    // ---- 11. debt append + English currency/status detection ----
    private static void DebtAndDetection()
    {
        var spec = Parse(
            "{\"title\":\"x\",\"language\":\"en\",\"entities\":[{\"key\":\"payments\"," +
            "\"sheet\":\"Payments\",\"title\":\"Payments\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"},{\"key\":\"amount\",\"label\":\"Amount\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"previous_debt\",\"label\":\"Previous debt\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"currency_type\",\"label\":\"Currency type\",\"type\":\"choice\",\"choices\":[\"Afghani\",\"Dollar\"]}," +
            "{\"key\":\"sale_status\",\"label\":\"Sale status\",\"type\":\"choice\",\"choices\":[\"Done\",\"Cancelled\"]}]," +
            "\"rows\":[{\"name\":\"A\",\"amount\":100,\"previous_debt\":10,\"currency_type\":\"Afghani\",\"sale_status\":\"Done\"}]}]}",
            "bughunt-db0137: english currency spec parses");
        if (spec == null) return;
        var pay = spec.Entity("payments");
        Check(AccountingSemantics.CurrencyField(pay) != null,
            "bughunt-db0137: Afghani/Dollar currency detected");
        Check(AccountingSemantics.ExcludedStatusFields(pay).Count > 0,
            "bughunt-db0137: sale_status Cancelled detected");
        int debtMetrics = spec.Summary.Metrics.Count(m =>
            m.Field == "previous_debt" || m.SumField == "previous_debt");
        // Per-currency (2) + blank (1), never an extra plain sum.
        Check(debtMetrics == 3 &&
              !spec.Summary.Metrics.Any(m => m.Aggregate == "sum" &&
                                             m.Field == "previous_debt"),
            "bughunt-db0137: debt split per currency, not double-counted",
            string.Join(",", spec.Summary.Metrics.Select(
                m => m.Aggregate + ":" + m.Field + "/" + m.SumField)));
    }

    // ---- 12. Word/PPT journal guards + preview honesty ----
    private static void WordPptJournalGuards()
    {
        var snap = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordRangeText,
            BeforeText = "old", AfterText = "new",
            HasWordParaState = true, WordParaStyle = "Title",
            WordParaAlignment = 2, WordParaFontName = "Calibri"
        };
        var partial = snap.ForPartialFailure();
        Check(partial.HasWordParaState &&
              partial.WordParaStyle == "Title" &&
              partial.WordParaAlignment == 2,
            "bughunt-db0137: partial copy keeps paragraph format state");
        var notesNoId = new JournalEntry
        {
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointNotesText,
                SlideIndex = 2, BeforeText = "a", AfterText = "b"
            }
        };
        Check(!notesNoId.Reversible,
            "bughunt-db0137: notes revert needs stable SlideId");
        notesNoId.Snapshot.SlideId = 256;
        notesNoId.DocumentKey = JournalEntry.DocumentKeyFor(
            @"C:\Docs\Deck.pptx"); // db2207 guard, db0937b
        Check(notesNoId.Reversible,
            "bughunt-db0137: notes revert with SlideId reversible");
        var shapeNameOnly = new JournalEntry
        {
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointShapeText,
                SlideId = 256, ShapeName = "Title 1",
                BeforeText = "a", AfterText = "b"
            }
        };
        Check(!shapeNameOnly.Reversible,
            "bughunt-db0137: shape text revert needs ShapeId, not name");
        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "OMNIX.sln")))
        {
            Func<string, string> read = rel =>
            {
                string path = Path.Combine(cwd,
                    rel.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(path) ? File.ReadAllText(path) : "";
            };
            string word = read("src/OMNIX.Core/Context/WordHostAdapter.cs");
            string ppt = read(
                "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
            Check(word.Contains("AfterText = \"\\r\" + after"),
                "bughunt-db0137: append snapshot after-text starts with CR");
            Check(ppt.Contains("msoMixed is unknown"),
                "bughunt-db0137: msoMixed captured as unknown");
        }
        string preview = WordLane.PreviewText("HYPERLINK.BOOKMARK",
            new JObject { ["bookmark"] = "Intro_1" });
        Check(preview.Contains("Journal Reject is not available"),
            "bughunt-db0137: hyperlink.bookmark preview labels evidence-only",
            preview);
        string cc = WordLane.PreviewText("content_control.set_text",
            new JObject { ["titleOrTag"] = "Name", ["text"] = "Ali" });
        Check(cc.Contains("Journal Reject is not available"),
            "bughunt-db0137: content_control preview labels evidence-only",
            cc);
    }
}
