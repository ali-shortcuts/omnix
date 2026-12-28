using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db0107d26 (2026-12-26 01:07 Kabul, database/Word/PPT lane):
// backlog — historical/metal codes XAU/XAG/TRL/GHC named no
// currency or collapsed into TRY/GHS; fa qualified currency
// names (دینار کویتی adjective forms, ریال عربستان, سوم
// ازبکی) split from / collapsed into the wrong code; more
// excluded-status nouns fa/en entered totals; model-plan
// submit-cap guidance (contract/Word/PPT playbooks said
// "first 12, then append" with no 60000-char per-submit cap
// and no fresh-segment route). Fresh adjacent: the document
// compiler refused >36 steps whole although fresh verified
// Word/PPT segments exist exactly to pass that wall, and
// the compiled-plan hint routed >36-step plans to append,
// which the 36-step cap then refuses. COM unprovable here.
internal static class BughuntDb0107d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        MetalCurrencies();
        HistoricalCurrencies();
        CanonicalMetalHistorical();
        FaQualifiedCanonical();
        FaQualifiedLabels();
        StatusForms();
        CompilerSegments();
        SubmitCapGuidance();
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

    private static void MetalCurrencies()
    {
        // XAU/XAG (ISO metal codes, price per troy ounce)
        // named no currency, so a gold-shop نرخ انس طلا
        // total summed with افغانی. Bare طلا/نقره/gold/
        // silver are the metal itself, never a currency.
        Check(SameCodes("نرخ (انس طلا)", "XAU") &&
              SameCodes("نرخ (طلای جهانی)", "XAU") &&
              SameCodes("Rate (gold ounce)", "XAU") &&
              SameCodes("Rate (troy ounce of gold)", "XAU") &&
              SameCodes("نرخ (XAU)", "XAU") &&
              SameCodes("مبلغ (طلا)") &&
              SameCodes("Amount (gold)") &&
              SameCodes("نرخ (انس طلا و دالر)", "XAU", "USD"),
            "db0107d26: XAU gold ounce, bare طلا trap",
            Codes("نرخ (انس طلا)"));
        Check(SameCodes("نرخ (انس نقره)", "XAG") &&
              SameCodes("نرخ (نقره جهانی)", "XAG") &&
              SameCodes("Rate (silver ounce)", "XAG") &&
              SameCodes("نرخ (XAG)", "XAG") &&
              SameCodes("مبلغ (نقره)") &&
              SameCodes("Amount (silver)") &&
              SameCodes("نرخ (انس طلا و انس نقره)",
                  "XAU", "XAG"),
            "db0107d26: XAG silver ounce, bare نقره trap",
            Codes("نرخ (انس نقره)"));
    }

    private static void HistoricalCurrencies()
    {
        // TRL (pre-2005 Turkish lira, 1 TRY = 1,000,000
        // TRL) collapsed into TRY; GHC (pre-2007 Ghana
        // cedi, 1 GHS = 10,000 GHC) into GHS. Legacy
        // amounts must never sum with the successor.
        Check(SameCodes("مبلغ (لیره قدیم ترکیه)", "TRL") &&
              SameCodes("مبلغ (لیره قدیم)", "TRL") &&
              SameCodes("Amount (old Turkish lira)", "TRL") &&
              SameCodes("مبلغ (TRL)", "TRL") &&
              SameCodes("مبلغ (لیره)", "TRY") &&
              SameCodes("مبلغ (لیره قدیم و لیره)",
                  "TRL", "TRY"),
            "db0107d26: TRL old lira, not TRY",
            Codes("مبلغ (لیره قدیم ترکیه)"));
        Check(SameCodes("مبلغ (سدی قدیم غنا)", "GHC") &&
              SameCodes("مبلغ (سدی قدیم)", "GHC") &&
              SameCodes("Amount (old Ghana cedi)", "GHC") &&
              SameCodes("Amount (old Ghanaian cedi)", "GHC") &&
              SameCodes("مبلغ (GHC)", "GHC") &&
              SameCodes("مبلغ (سدی غنا)", "GHS") &&
              SameCodes("مبلغ (سدی قدیم غنا و سدی غنا)",
                  "GHC", "GHS") &&
              SameCodes("مبلغ (سدی)"),
            "db0107d26: GHC old cedi, not GHS",
            Codes("مبلغ (سدی قدیم غنا)"));
    }

    private static void CanonicalMetalHistorical()
    {
        Check(Canon("انس طلا") == "cur:XAU" &&
              Canon("طلای جهانی") == "cur:XAU" &&
              Canon("gold ounce") == "cur:XAU" &&
              Canon("xau") == "cur:XAU" &&
              Canon("طلا") == null &&
              Canon("gold") == null &&
              Canon("انس نقره") == "cur:XAG" &&
              Canon("silver ounce") == "cur:XAG" &&
              Canon("xag") == "cur:XAG" &&
              Canon("نقره") == null &&
              Canon("لیره قدیم") == "cur:TRL" &&
              Canon("لیره قدیم ترکیه") == "cur:TRL" &&
              Canon("old turkish lira") == "cur:TRL" &&
              Canon("trl") == "cur:TRL" &&
              Canon("سدی قدیم") == "cur:GHC" &&
              Canon("سدی قدیم غنا") == "cur:GHC" &&
              Canon("old ghana cedi") == "cur:GHC" &&
              Canon("ghc") == "cur:GHC",
            "db0107d26: metal/historical canonical labels",
            string.Join(",", new[]
            {
                Canon("انس طلا"), Canon("انس نقره"),
                Canon("لیره قدیم"), Canon("سدی قدیم")
            }));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "انس طلا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "لیره", "لیره قدیم")) != null &&
              AccountingSemantics.IsCurrencyChoice("xau") &&
              AccountingSemantics.IsCurrencyChoice("xag") &&
              AccountingSemantics.IsCurrencyChoice("trl") &&
              AccountingSemantics.IsCurrencyChoice("ghc") &&
              AccountingSemantics.IsCurrencyChoice("gold ounce"),
            "db0107d26: metal/historical choice splits");
        Check(Decimals("(انس طلا)") == 2 &&
              Decimals("(انس نقره)") == 2 &&
              Decimals("(لیره قدیم)") == 2 &&
              Decimals("(سدی قدیم غنا)") == 2,
            "db0107d26: metal/historical keep cents",
            Convert.ToString(Decimals("(انس طلا)")));
    }

    private static void FaQualifiedCanonical()
    {
        // Dari adjective forms of qualified currencies
        // canonicalised to nothing, splitting دینار کویتی
        // from KWD in one dimension (English qualified
        // forms were fixed last cycle; fa were backlog).
        Check(Canon("دینار کویتی") == "cur:KWD" &&
              Canon("دینار بحرینی") == "cur:BHD" &&
              Canon("دینار اردنی") == "cur:JOD" &&
              Canon("دینار عراقی") == "cur:IQD" &&
              Canon("دینار تونسی") == "cur:TND" &&
              Canon("دینار لیبیایی") == "cur:LYD" &&
              Canon("دینار الجزایری") == "cur:DZD" &&
              Canon("ریال عمانی") == "cur:OMR" &&
              Canon("ریال یمنی") == "cur:YER" &&
              Canon("ریال عربستان") == "cur:SAR" &&
              Canon("درهم اماراتی") == "cur:AED" &&
              Canon("درهم مراکشی") == "cur:MAD" &&
              Canon("پوند بریتانیایی") == "cur:GBP" &&
              Canon("پوند بریتانیا") == "cur:GBP" &&
              Canon("پوند لبنانی") == "cur:LBP" &&
              Canon("پوند سوری") == "cur:SYP" &&
              Canon("لیره ترکی") == "cur:TRY" &&
              Canon("لیره لبنانی") == "cur:LBP" &&
              Canon("روبل روسی") == "cur:RUB" &&
              Canon("روبل بلاروسی") == "cur:BYN",
            "db0107d26: fa qualified dinar/rial/etc canonical",
            string.Join(",", new[]
            {
                Canon("دینار کویتی"), Canon("ریال عربستان"),
                Canon("درهم اماراتی"), Canon("پوند بریتانیایی")
            }));
        Check(Canon("فرانک سوئیسی") == "cur:CHF" &&
              Canon("کرون سوئدی") == "cur:SEK" &&
              Canon("کرون نروژی") == "cur:NOK" &&
              Canon("کرون دانمارکی") == "cur:DKK" &&
              Canon("کرون چکی") == "cur:CZK" &&
              Canon("کرون ایسلندی") == "cur:ISK" &&
              Canon("منات آذربایجانی") == "cur:AZN" &&
              Canon("منات ترکمنی") == "cur:TMT" &&
              Canon("سوم ازبکی") == "cur:UZS" &&
              Canon("سوم قرقیزی") == "cur:KGS" &&
              Canon("تنگه قزاقستانی") == "cur:KZT" &&
              Canon("سومونی تاجیکستانی") == "cur:TJS" &&
              Canon("ین ژاپنی") == "cur:JPY" &&
              Canon("یوان چینی") == "cur:CNY" &&
              Canon("شیلینگ کنیایی") == "cur:KES" &&
              Canon("پزو مکزیکی") == "cur:MXN" &&
              Canon("دالر نیوزیلندی") == "cur:NZD" &&
              Canon("دالر هنگ کنگی") == "cur:HKD" &&
              Canon("دالر سنگاپوری") == "cur:SGD" &&
              Canon("روپیه سریلانکایی") == "cur:LKR",
            "db0107d26: fa qualified franc/krone/etc canonical",
            string.Join(",", new[]
            {
                Canon("فرانک سوئیسی"), Canon("کرون سوئدی"),
                Canon("سوم ازبکی"), Canon("تنگه قزاقستانی")
            }));
    }

    private static void FaQualifiedLabels()
    {
        // ریال عربستان read as IRR (Saudi + Iranian rials
        // summed); سوم ازبکی/قرقیزی named no currency.
        Check(SameCodes("مبلغ (ریال عربستان)", "SAR") &&
              SameCodes("مبلغ (ریال عربستان و ریال)",
                  "SAR", "IRR") &&
              SameCodes("مبلغ (سوم ازبکی)", "UZS") &&
              SameCodes("مبلغ (سوم قرقیزی)", "KGS") &&
              SameCodes("مبلغ (دینار کویتی)", "KWD") &&
              SameCodes("مبلغ (فرانک سوئیسی)", "CHF") &&
              SameCodes("مبلغ (کرون سوئدی)", "SEK") &&
              SameCodes("مبلغ (منات آذربایجانی)", "AZN"),
            "db0107d26: fa qualified labels",
            Codes("مبلغ (ریال عربستان)") + "/" +
            Codes("مبلغ (سوم ازبکی)"));
    }

    private static void StatusForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال",
                "غایب", "غیبت", "زندانی", "محبوس",
                "گندیده", "زنگ‌زده", "ترک‌خورده",
                "شکستگی", "پوسیدگی", "تقلب", "جعل",
                "اختلاس", "فساد", "استعفانامه",
                "لغونامه", "فسخنامه", "فرار",
                "absent", "absence", "imprisoned",
                "jailed", "fraud", "fraudulent",
                "forgery", "embezzled", "embezzlement",
                "expiration", "invalidity",
                "charged back"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db0107d26: excluded-status noun forms fa/en",
            string.Join(",", field.Choices.Skip(1)
                .Where(c => !excluded.Contains(c))));
        // Traps stay counted: present/sick/on-leave staff
        // are still paid, arrears/معوق debt is still owed.
        var traps = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "حاضر", "بیمار", "مرخصی", "معوق",
                "present", "sick", "on leave", "arrears"
            }
        };
        var trapExcluded =
            AccountingSemantics.ExcludedValuesFor(traps);
        Check(trapExcluded.Length == 0,
            "db0107d26: status traps stay counted",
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

    private static void CompilerSegments()
    {
        // Fresh verified segments let Word/PPT pass the
        // 36-step plan wall, but the compiler refused
        // >36 steps whole, so a 40-paragraph document or
        // 37-slide deck could never compile at all.
        var paragraphs = new JArray();
        for (int i = 0; i < 40; i++)
            paragraphs.Add(new JObject
            {
                ["text"] = "بند " + i, ["role"] = "body"
            });
        int wordSteps = -1;
        try
        {
            wordSteps = DocumentCompiler
                .CompileWordParagraphs(paragraphs, true).Count;
        }
        catch (ArgumentException) { }
        var slides = new JArray();
        for (int i = 0; i < 37; i++)
            slides.Add(new JObject
            {
                ["title"] = "s" + i, ["body"] = "b" + i
            });
        int deckSteps = -1;
        try
        {
            deckSteps = DocumentCompiler
                .CompileDeck(slides, 1).Count;
        }
        catch (ArgumentException) { }
        Check(wordSteps == 40 && deckSteps == 37,
            "db0107d26: compiler passes 36-step wall",
            "word=" + wordSteps + " deck=" + deckSteps);
        // The compiled bound still refuses unbounded
        // content, naming the real cap.
        var huge = new JArray();
        for (int i = 0; i < 241; i++)
            huge.Add(new JObject
            {
                ["text"] = "بند " + i, ["role"] = "body"
            });
        string refusal = "";
        try
        {
            DocumentCompiler.CompileWordParagraphs(huge, true);
        }
        catch (ArgumentException ex) { refusal = ex.Message; }
        Check(refusal.Contains("240"),
            "db0107d26: compiler bound names 240 cap",
            refusal);
        // Segment size still shrinks under the char cap.
        var big = new JArray();
        for (int i = 0; i < 12; i++)
            big.Add(new JObject
            {
                ["title"] = "s" + i,
                ["body"] = new string('x', 9000)
            });
        int segment = DocumentCompiler.SegmentSteps(
            DocumentCompiler.CompileDeck(big, 1));
        Check(segment >= 1 && segment < 12,
            "db0107d26: deck segment still shrinks",
            "segment=" + segment);
    }

    private static void SubmitCapGuidance()
    {
        // A >36-step compiled plan routed to append is
        // refused by the 36-step cap; the hint must route
        // it (like the >400k-char plan) to fresh segments.
        string playbooks = Source("src", "OMNIX.Core", "Agent",
            "OfficePlaybooks.cs");
        Check(playbooks.Contains("MaxModelPlanSteps") &&
              playbooks.Contains("fresh"),
            "db0107d26: hint fresh-segments over 36 steps");
        // Playbooks told the model "first 12, then
        // append" with no per-submit char cap: a 12-step
        // segment over 60000 chars was refused with no
        // guidance the model had ever seen.
        string contract = Source("src", "OMNIX.Core", "Agent",
            "Playbooks", "contract.md");
        string word = Source("src", "OMNIX.Core", "Agent",
            "Playbooks", "Word.md");
        string ppt = Source("src", "OMNIX.Core", "Agent",
            "Playbooks", "PowerPoint.md");
        Check(contract.Contains("60000") &&
              contract.Contains("fresh") &&
              word.Contains("submitHint") &&
              word.Contains("60000") &&
              ppt.Contains("submitHint") &&
              ppt.Contains("60000"),
            "db0107d26: playbooks state submit char cap");
        // The cap refusal itself must say how to split.
        string plan = Source("src", "OMNIX.Core", "Agent",
            "ExecutionPlan.cs");
        int at = plan.IndexOf("Plan exceeds",
            StringComparison.Ordinal);
        string window = at < 0 ? "" : plan.Substring(at,
            Math.Min(700, plan.Length - at));
        Check(window.Contains("append") &&
              window.Contains("fresh"),
            "db0107d26: cap refusal explains split",
            window);
    }
}
