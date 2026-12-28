using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db0137d26 (2026-12-26 01:37 Kabul, database/Word/PPT lane):
// backlog — historical DEM/FRF/ITL/VEB/ZWL named no currency
// or collapsed into CHF/TRY/VES/ZWG; metals XPT/XPD named
// none; more fa qualified adjective forms (دالر کانادایی,
// پوند مصری, روپیه هندی...) split from their codes; more
// excluded-status nouns fa/en entered totals (traps that
// must still count pinned). Fresh adjacent: compiler
// section/notes step budgets at the 240 bound, segment
// chunks honouring the 60000-char submit cap, and plan
// step-cap refusals naming the real split route. COM
// unprovable here.
internal static class BughuntDb0137d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        HistoricalCurrencies();
        HistoricalVebZwl();
        MetalCurrencies();
        CanonicalHistoricalMetal();
        FaQualifiedCanonical();
        FaQualifiedLabels();
        StatusForms();
        CompilerCaps();
        PlanCapGuidance();
    }

    private static string Codes(string label)
    {
        return string.Join(",", AccountingSemantics
            .CurrenciesNamedInLabel(label));
    }

    private static bool SameCodes(string label, params string[] codes)
    {
        var got = AccountingSemantics.CurrenciesNamedInLabel(label);
        return got.Length == codes.Length &&
               codes.All(c => got.Contains(c));
    }

    private static string Canon(string choice)
    {
        return AccountingSemantics.CanonicalDimensionChoice(choice);
    }

    private static DbEntity ChoiceEntity(params string[] choices)
    {
        return new DbEntity
        {
            Key = "sales",
            Fields = new List<DbField>
            {
                new DbField
                {
                    Key = "pay_currency", Label = "نوع پرداخت",
                    Type = "choice",
                    Choices = new List<string>(choices)
                },
                new DbField
                {
                    Key = "amount", Label = "مبلغ", Type = "money"
                }
            }
        };
    }

    private static int? Decimals(string label)
    {
        var e = new DbEntity
        {
            Key = "ex",
            Fields = new List<DbField>
            {
                new DbField
                { Key = "qty", Label = "تعداد", Type = "number" },
                new DbField
                { Key = "rate", Label = "نرخ " + label, Type = "money" },
                new DbField
                {
                    Key = "total", Label = "مجموع " + label,
                    Type = "formula", Formula = "{qty}*{rate}"
                }
            }
        };
        return AccountingSemantics.MoneyDecimals(e, e.Field("total"));
    }

    private static void HistoricalCurrencies()
    {
        // DEM (German mark, pre-euro) named no currency;
        // bare مارک is a brand, مارک بوسنیا stays BAM.
        Check(SameCodes("مبلغ (مارک آلمان)", "DEM") &&
              SameCodes("مبلغ (مارک آلمانی)", "DEM") &&
              SameCodes("Amount (German mark)", "DEM") &&
              SameCodes("Amount (Deutsche Mark)", "DEM") &&
              SameCodes("مبلغ (DEM)", "DEM") &&
              SameCodes("مبلغ (مارک)") &&
              SameCodes("مبلغ (مارک بوسنیا)", "BAM") &&
              SameCodes("مبلغ (مارک آلمان و مارک بوسنیا)",
                  "DEM", "BAM"),
            "db0137d26: DEM German mark, bare مارک trap",
            Codes("مبلغ (مارک آلمان)"));
        // FRF (French franc, pre-euro) collapsed into CHF.
        Check(SameCodes("مبلغ (فرانک فرانسه)", "FRF") &&
              SameCodes("مبلغ (فرانک فرانسوی)", "FRF") &&
              SameCodes("Amount (French franc)", "FRF") &&
              SameCodes("مبلغ (FRF)", "FRF") &&
              SameCodes("مبلغ (فرانک)", "CHF") &&
              SameCodes("مبلغ (فرانک فرانسه و فرانک)",
                  "FRF", "CHF"),
            "db0137d26: FRF French franc, not CHF",
            Codes("مبلغ (فرانک فرانسه)"));
        // ITL (Italian lira, pre-euro) collapsed into TRY.
        Check(SameCodes("مبلغ (لیره ایتالیا)", "ITL") &&
              SameCodes("مبلغ (لیره ایتالیایی)", "ITL") &&
              SameCodes("Amount (Italian lira)", "ITL") &&
              SameCodes("مبلغ (ITL)", "ITL") &&
              SameCodes("مبلغ (لیره)", "TRY") &&
              SameCodes("مبلغ (لیره ایتالیا و لیره)",
                  "ITL", "TRY"),
            "db0137d26: ITL Italian lira, not TRY",
            Codes("مبلغ (لیره ایتالیا)"));
    }

    private static void HistoricalVebZwl()
    {
        // VEB (pre-2008 bolivar, 1 VEF = 1000 VEB) read as
        // current VES; legacy amounts must not sum with it.
        Check(SameCodes("مبلغ (بولیوار قدیم)", "VEB") &&
              SameCodes("Amount (old bolivar)", "VEB") &&
              SameCodes("Amount (old Venezuelan bolivar)",
                  "VEB") &&
              SameCodes("مبلغ (VEB)", "VEB") &&
              SameCodes("مبلغ (بولیوار)", "VES") &&
              SameCodes("مبلغ (بولیوار قدیم و بولیوار)",
                  "VEB", "VES"),
            "db0137d26: VEB old bolivar, not VES",
            Codes("مبلغ (بولیوار قدیم)"));
        // ZWL (pre-2024 Zimbabwe dollar) read as ZWG.
        Check(SameCodes("مبلغ (دالر قدیم زیمبابوی)", "ZWL") &&
              SameCodes("Amount (old Zimbabwe dollar)", "ZWL") &&
              SameCodes("مبلغ (ZWL)", "ZWL") &&
              SameCodes("مبلغ (دالر زیمبابوی)", "ZWG") &&
              SameCodes("مبلغ (دالر قدیم زیمبابوی و دالر زیمبابوی)",
                  "ZWL", "ZWG"),
            "db0137d26: ZWL old Zimbabwe dollar, not ZWG",
            Codes("مبلغ (دالر قدیم زیمبابوی)"));
    }

    private static void MetalCurrencies()
    {
        // XPT/XPD (ISO metal codes, price per troy ounce)
        // named no currency. Bare پلاتین/پالادیوم are the
        // metal itself, never a currency.
        Check(SameCodes("نرخ (انس پلاتین)", "XPT") &&
              SameCodes("نرخ (پلاتین جهانی)", "XPT") &&
              SameCodes("Rate (platinum ounce)", "XPT") &&
              SameCodes("نرخ (XPT)", "XPT") &&
              SameCodes("مبلغ (پلاتین)") &&
              SameCodes("Amount (platinum)") &&
              SameCodes("نرخ (انس طلا و انس پلاتین)",
                  "XAU", "XPT"),
            "db0137d26: XPT platinum ounce, bare trap",
            Codes("نرخ (انس پلاتین)"));
        Check(SameCodes("نرخ (انس پالادیوم)", "XPD") &&
              SameCodes("نرخ (پالادیوم جهانی)", "XPD") &&
              SameCodes("Rate (palladium ounce)", "XPD") &&
              SameCodes("نرخ (XPD)", "XPD") &&
              SameCodes("مبلغ (پالادیوم)") &&
              SameCodes("Amount (palladium)"),
            "db0137d26: XPD palladium ounce, bare trap",
            Codes("نرخ (انس پالادیوم)"));
    }

    private static void CanonicalHistoricalMetal()
    {
        Check(Canon("مارک آلمان") == "cur:DEM" &&
              Canon("مارک آلمانی") == "cur:DEM" &&
              Canon("german mark") == "cur:DEM" &&
              Canon("deutsche mark") == "cur:DEM" &&
              Canon("dem") == "cur:DEM" &&
              Canon("مارک") == null &&
              Canon("فرانک فرانسه") == "cur:FRF" &&
              Canon("فرانک فرانسوی") == "cur:FRF" &&
              Canon("french franc") == "cur:FRF" &&
              Canon("frf") == "cur:FRF" &&
              Canon("لیره ایتالیا") == "cur:ITL" &&
              Canon("لیره ایتالیایی") == "cur:ITL" &&
              Canon("italian lira") == "cur:ITL" &&
              Canon("itl") == "cur:ITL" &&
              Canon("بولیوار قدیم") == "cur:VEB" &&
              Canon("old bolivar") == "cur:VEB" &&
              Canon("veb") == "cur:VEB" &&
              Canon("دالر قدیم زیمبابوی") == "cur:ZWL" &&
              Canon("old zimbabwe dollar") == "cur:ZWL" &&
              Canon("zwl") == "cur:ZWL" &&
              Canon("انس پلاتین") == "cur:XPT" &&
              Canon("platinum ounce") == "cur:XPT" &&
              Canon("xpt") == "cur:XPT" &&
              Canon("پلاتین") == null &&
              Canon("انس پالادیوم") == "cur:XPD" &&
              Canon("palladium ounce") == "cur:XPD" &&
              Canon("xpd") == "cur:XPD" &&
              Canon("پالادیوم") == null,
            "db0137d26: historical/metal canonical labels",
            string.Join(",", new[]
            {
                Canon("مارک آلمان"), Canon("فرانک فرانسه"),
                Canon("لیره ایتالیا"), Canon("انس پلاتین")
            }));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "یورو", "مارک آلمان")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "فرانک", "فرانک فرانسه")) != null &&
              AccountingSemantics.IsCurrencyChoice("dem") &&
              AccountingSemantics.IsCurrencyChoice("frf") &&
              AccountingSemantics.IsCurrencyChoice("itl") &&
              AccountingSemantics.IsCurrencyChoice("veb") &&
              AccountingSemantics.IsCurrencyChoice("zwl") &&
              AccountingSemantics.IsCurrencyChoice("xpt") &&
              AccountingSemantics.IsCurrencyChoice("xpd") &&
              AccountingSemantics.IsCurrencyChoice(
                  "platinum ounce"),
            "db0137d26: historical/metal choice splits");
        Check(Decimals("(مارک آلمان)") == 2 &&
              Decimals("(فرانک فرانسه)") == 2 &&
              Decimals("(لیره ایتالیا)") == 2 &&
              Decimals("(بولیوار قدیم)") == 2 &&
              Decimals("(دالر قدیم زیمبابوی)") == 2 &&
              Decimals("(انس پلاتین)") == 2 &&
              Decimals("(انس پالادیوم)") == 2,
            "db0137d26: historical/metal keep cents",
            Convert.ToString(Decimals("(مارک آلمان)")));
    }

    private static void FaQualifiedCanonical()
    {
        // More Dari adjective forms canonicalised to
        // nothing, splitting دالر کانادایی from CAD etc.
        Check(Canon("دالر کانادایی") == "cur:CAD" &&
              Canon("دالر استرالیایی") == "cur:AUD" &&
              Canon("دالر تایوانی") == "cur:TWD" &&
              Canon("دالر جامائیکایی") == "cur:JMD" &&
              Canon("دالر برمودایی") == "cur:BMD" &&
              Canon("پوند مصری") == "cur:EGP" &&
              Canon("پوند سودانی") == "cur:SDG" &&
              Canon("روپیه هندی") == "cur:INR" &&
              Canon("روپیه نپالی") == "cur:NPR" &&
              Canon("روپیه اندونزیایی") == "cur:IDR" &&
              Canon("ریال قطری") == "cur:QAR" &&
              Canon("دینار صربستانی") == "cur:RSD",
            "db0137d26: fa qualified dollar/pound/etc canonical",
            string.Join(",", new[]
            {
                Canon("دالر کانادایی"), Canon("پوند مصری"),
                Canon("روپیه هندی"), Canon("ریال قطری")
            }));
        Check(Canon("فرانک کنگویی") == "cur:CDF" &&
              Canon("فرانک رواندایی") == "cur:RWF" &&
              Canon("پزو فیلیپینی") == "cur:PHP" &&
              Canon("پزو شیلیایی") == "cur:CLP" &&
              Canon("پزو کلمبیایی") == "cur:COP" &&
              Canon("پزو آرژانتینی") == "cur:ARS" &&
              Canon("پزو کوبایی") == "cur:CUP" &&
              Canon("شیلینگ اوگاندایی") == "cur:UGX" &&
              Canon("شیلینگ تانزانیایی") == "cur:TZS" &&
              Canon("شیلینگ سومالیایی") == "cur:SOS" &&
              Canon("لئو رومانیایی") == "cur:RON" &&
              Canon("لئو مولداوایی") == "cur:MDL" &&
              Canon("سومونی تاجیکی") == "cur:TJS" &&
              Canon("تنگه قزاقی") == "cur:KZT" &&
              Canon("ین جاپانی") == "cur:JPY",
            "db0137d26: fa qualified franc/peso/etc canonical",
            string.Join(",", new[]
            {
                Canon("فرانک کنگویی"), Canon("پزو فیلیپینی"),
                Canon("شیلینگ اوگاندایی"), Canon("لئو رومانیایی")
            }));
    }

    private static void FaQualifiedLabels()
    {
        Check(SameCodes("مبلغ (دالر کانادایی)", "CAD") &&
              SameCodes("مبلغ (پوند مصری)", "EGP") &&
              SameCodes("مبلغ (روپیه هندی)", "INR") &&
              SameCodes("مبلغ (ریال قطری)", "QAR") &&
              SameCodes("مبلغ (فرانک کنگویی)", "CDF") &&
              SameCodes("مبلغ (پزو فیلیپینی)", "PHP") &&
              SameCodes("مبلغ (شیلینگ اوگاندایی)", "UGX") &&
              SameCodes("مبلغ (لئو رومانیایی)", "RON") &&
              SameCodes("مبلغ (دالر کانادایی و دالر)",
                  "CAD", "USD"),
            "db0137d26: fa qualified labels",
            Codes("مبلغ (دالر کانادایی)") + "/" +
            Codes("مبلغ (لئو رومانیایی)"));
    }

    private static void StatusForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال",
                "بازداشت", "محکوم", "محکومیت", "اسیر",
                "گروگان", "مرگ", "هلاکت", "شهید",
                "تبعید", "آلوده", "مسموم", "گندیدگی",
                "زنگ‌زدگی", "ترک‌خوردگی", "فرسوده",
                "مستهلک", "نکول", "چک برگشتی",
                "imprisonment", "conviction", "convicted",
                "hostage", "exile", "exiled",
                "contaminated", "poisoned", "spoilage",
                "corrosion", "corroded", "breakage",
                "depreciated", "mortality", "death"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db0137d26: excluded-status noun forms fa/en",
            string.Join(",", field.Choices.Skip(1)
                .Where(c => !excluded.Contains(c))));
        // Traps stay counted: healthy/fresh/second-hand/
        // repaired goods still sell, debtors still owe,
        // on-duty staff are still paid.
        var traps = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "سالم", "تازه", "نو", "دست‌دوم",
                "کهنه", "بدهکار", "قرضدار", "ضامن",
                "تعمیرشده", "حاضر", "مرخصی", "معوق",
                "healthy", "fresh", "second-hand", "used",
                "refurbished", "repaired", "on duty",
                "in service", "debtor", "arrears"
            }
        };
        var trapExcluded =
            AccountingSemantics.ExcludedValuesFor(traps);
        Check(trapExcluded.Length == 0,
            "db0137d26: status traps stay counted",
            string.Join(",", trapExcluded));
    }

    private static string Source(params string[] parts)
    {
        string cwd = System.IO.Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = System.IO.Path.Combine(path, part);
            if (System.IO.File.Exists(path))
                return System.IO.File.ReadAllText(path);
            cwd = System.IO.Directory.GetParent(cwd) == null
                ? null : System.IO.Directory.GetParent(cwd).FullName;
        }
        return "";
    }

    private static void CompilerCaps()
    {
        // Sections compile title + 2 steps each: 119
        // sections = 239 steps pass, 120 = 241 refuse
        // naming the 240 compiled bound.
        var sections = new JArray();
        for (int i = 0; i < 119; i++)
            sections.Add(new JObject
            {
                ["heading"] = "h" + i, ["body"] = "b" + i
            });
        int sectionSteps = -1;
        try
        {
            sectionSteps = DocumentCompiler
                .CompileWordSections("t", sections, true).Count;
        }
        catch (ArgumentException) { }
        sections.Add(new JObject
        {
            ["heading"] = "h119", ["body"] = "b119"
        });
        string sectionRefusal = "";
        try
        {
            DocumentCompiler.CompileWordSections(
                "t", sections, true);
        }
        catch (ArgumentException ex)
        { sectionRefusal = ex.Message; }
        Check(sectionSteps == 239 &&
              sectionRefusal.Contains("240"),
            "db0137d26: sections 239 pass, 241 refuse 240",
            "steps=" + sectionSteps + " " + sectionRefusal);
        // Noted slides compile 2 steps each: 120 noted
        // slides = 240 pass, 121 refuse before compiling.
        var slides = new JArray();
        for (int i = 0; i < 120; i++)
            slides.Add(new JObject
            {
                ["title"] = "s" + i, ["body"] = "b" + i,
                ["notes"] = "n" + i
            });
        int deckSteps = -1;
        try
        {
            deckSteps = DocumentCompiler
                .CompileDeck(slides, 1).Count;
        }
        catch (ArgumentException) { }
        slides.Add(new JObject
        {
            ["title"] = "s120", ["body"] = "b120",
            ["notes"] = "n120"
        });
        string deckRefusal = "";
        try { DocumentCompiler.CompileDeck(slides, 1); }
        catch (ArgumentException ex) { deckRefusal = ex.Message; }
        Check(deckSteps == 240 && deckRefusal.Contains("240"),
            "db0137d26: noted deck 240 pass, 242 refuse 240",
            "steps=" + deckSteps + " " + deckRefusal);
        // Every chunk of the returned segment size fits
        // the 60000-char submit cap, varied step sizes too.
        var varied = new JArray();
        for (int i = 0; i < 24; i++)
            varied.Add(new JObject
            {
                ["title"] = "s" + i,
                ["body"] = new string('x',
                    i % 3 == 0 ? 9000 : 100)
            });
        var steps = DocumentCompiler.CompileDeck(varied, 1);
        int segment = DocumentCompiler.SegmentSteps(steps);
        bool chunksFit = segment >= 1;
        for (int at = 0; at < steps.Count; at += segment)
        {
            var chunk = new JArray();
            for (int i = at; i < Math.Min(
                     at + segment, steps.Count); i++)
                chunk.Add(steps[i].DeepClone());
            var plan = new JObject
            {
                ["append"] = true, ["steps"] = chunk
            };
            if (plan.ToString(Newtonsoft.Json.Formatting.None)
                    .Length > 60000)
                chunksFit = false;
        }
        Check(chunksFit && segment < 12,
            "db0137d26: segment chunks fit submit cap",
            "segment=" + segment);
    }

    private static void PlanCapGuidance()
    {
        // Step-cap refusals must name the split route:
        // append segments to 36, then fresh Word/PPT
        // plans; an append over 12 must say split it.
        string plan = Source("src", "OMNIX.Core", "Agent",
            "ExecutionPlan.cs");
        int at = plan.IndexOf("Append requires",
            StringComparison.Ordinal);
        string appendWindow = at < 0 ? "" : plan.Substring(at,
            Math.Min(500, plan.Length - at));
        Check(appendWindow.Contains("split") ||
              appendWindow.Contains("Split"),
            "db0137d26: append refusal explains split",
            appendWindow);
        int limitAt = plan.IndexOf("Plan step cap",
            StringComparison.Ordinal);
        string limitWindow = limitAt < 0 ? "" :
            plan.Substring(Math.Max(0, limitAt - 200),
                Math.Min(900, plan.Length -
                    Math.Max(0, limitAt - 200)));
        Check(limitWindow.Contains("fresh") &&
              limitWindow.Contains("append"),
            "db0137d26: step-cap refusal explains route",
            limitWindow);
    }
}
