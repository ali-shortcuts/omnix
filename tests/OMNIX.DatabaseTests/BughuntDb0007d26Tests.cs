using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db0007d26 (2026-12-26 00:07 Kabul, database/Word/PPT lane):
// backlog — XCG-type codes: the circulating ISO remainder
// BMD/XCG/SVC/ILS/KPW/PGK/SLE (+ legacy SLL) named no
// currency or collapsed into USD/KRW/LEU; more excluded-
// status noun forms (invalid/تقلبی/انصراف...) entered
// totals; other submit-cap paths: append re-imposed the
// 60000-char cap on the COMBINED plan, so segmented
// Word/deck plans over 60k total still could not submit,
// and a compiled plan over the checkpoint cap got an
// append hint that could never succeed. Fresh: CNY/yen/
// won/tenge/somoni and English qualified names (Canadian
// dollar, Saudi riyal...) split from their codes in
// canonical choices. COM unprovable here.
internal static class BughuntDb0007d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        BacklogCurrencies();
        FreshCurrencies();
        CanonicalAndDecimals();
        EnglishQualifiedCanonical();
        StatusForms();
        SubmitCapPaths();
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

    private static void BacklogCurrencies()
    {
        // BMD collapsed into USD; XCG (Caribbean guilder,
        // ANG's 2025 successor) and SVC/ILS named none.
        // Bare گیلدر/کولون stay traps (historical Dutch /
        // anatomy + CRC).
        Check(SameCodes("مبلغ (دالر برمودا)", "BMD") &&
              SameCodes("Amount (Bermudian dollar)", "BMD") &&
              SameCodes("Amount (Bermuda dollar)", "BMD") &&
              SameCodes("مبلغ (BMD)", "BMD") &&
              SameCodes("مبلغ (دالر برمودا و دالر)", "BMD", "USD"),
            "db0007d26: BMD bermudian dollar",
            Codes("مبلغ (دالر برمودا)"));
        Check(SameCodes("مبلغ (گیلدر کارائیب)", "XCG") &&
              SameCodes("Amount (Caribbean guilder)", "XCG") &&
              SameCodes("مبلغ (XCG)", "XCG") &&
              SameCodes("مبلغ (گیلدر آنتیل و گیلدر کارائیب)",
                  "ANG", "XCG") &&
              SameCodes("مبلغ (گیلدر)"),
            "db0007d26: XCG caribbean guilder",
            Codes("مبلغ (گیلدر کارائیب)"));
        Check(SameCodes("مبلغ (کولون السالوادور)", "SVC") &&
              SameCodes("مبلغ (کولون ال سالوادور)", "SVC") &&
              SameCodes("Amount (Salvadoran colon)", "SVC") &&
              SameCodes("Amount (Salvadoran colón)", "SVC") &&
              SameCodes("مبلغ (SVC)", "SVC") &&
              SameCodes("مبلغ (کولون کاستاریکا و کولون السالوادور)",
                  "CRC", "SVC") &&
              SameCodes("مبلغ (کولون)"),
            "db0007d26: SVC salvadoran colon",
            Codes("مبلغ (کولون السالوادور)"));
        Check(SameCodes("مبلغ (شیکل اسرائیل)", "ILS") &&
              SameCodes("مبلغ (شیکل)", "ILS") &&
              SameCodes("Amount (Israeli shekel)", "ILS") &&
              SameCodes("Amount (shekel)", "ILS") &&
              SameCodes("مبلغ (ILS)", "ILS") &&
              SameCodes("مبلغ (₪)", "ILS"),
            "db0007d26: ILS shekel", Codes("مبلغ (شیکل)"));
    }

    private static void FreshCurrencies()
    {
        // KPW collapsed into KRW (bare وون); PGK named
        // none; SLE read as LEU (لئو hides in لئون) and
        // legacy SLL (1000:1 redenomination) must stay a
        // separate currency, never summed with SLE.
        Check(SameCodes("مبلغ (وون کره شمالی)", "KPW") &&
              SameCodes("Amount (North Korean won)", "KPW") &&
              SameCodes("مبلغ (KPW)", "KPW") &&
              SameCodes("مبلغ (وون)", "KRW") &&
              SameCodes("مبلغ (وون کره جنوبی)", "KRW") &&
              SameCodes("Amount (South Korean won)", "KRW") &&
              SameCodes("مبلغ (وون کره شمالی و وون)", "KPW", "KRW") &&
              SameCodes("مبلغ (وون کره شمالی و وون کره جنوبی)",
                  "KPW", "KRW"),
            "db0007d26: KPW vs KRW won",
            Codes("مبلغ (وون کره شمالی)"));
        Check(SameCodes("مبلغ (کینا پاپوآ گینه نو)", "PGK") &&
              SameCodes("مبلغ (کینا)", "PGK") &&
              SameCodes("Amount (Papua New Guinea kina)", "PGK") &&
              SameCodes("Amount (kina)", "PGK") &&
              SameCodes("مبلغ (PGK)", "PGK"),
            "db0007d26: PGK kina", Codes("مبلغ (کینا)"));
        Check(SameCodes("مبلغ (لئون سیرالئون)", "SLE") &&
              SameCodes("مبلغ (لئون)", "SLE") &&
              SameCodes("Amount (Sierra Leone leone)", "SLE") &&
              SameCodes("Amount (leone)", "SLE") &&
              SameCodes("مبلغ (SLE)", "SLE") &&
              SameCodes("مبلغ (لئون قدیم)", "SLL") &&
              SameCodes("Amount (old leone)", "SLL") &&
              SameCodes("مبلغ (SLL)", "SLL") &&
              SameCodes("مبلغ (لئون و لئون قدیم)", "SLE", "SLL"),
            "db0007d26: SLE/SLL leone, not LEU",
            Codes("مبلغ (لئون)"));
    }

    private static void CanonicalAndDecimals()
    {
        Check(Canon("دالر برمودا") == "cur:BMD" &&
              Canon("bermudian dollar") == "cur:BMD" &&
              Canon("bmd") == "cur:BMD" &&
              Canon("گیلدر کارائیب") == "cur:XCG" &&
              Canon("caribbean guilder") == "cur:XCG" &&
              Canon("xcg") == "cur:XCG" &&
              Canon("گیلدر") == null &&
              Canon("کولون السالوادور") == "cur:SVC" &&
              Canon("salvadoran colon") == "cur:SVC" &&
              Canon("svc") == "cur:SVC" &&
              Canon("کولون") == null &&
              Canon("شیکل اسرائیل") == "cur:ILS" &&
              Canon("شیکل") == "cur:ILS" &&
              Canon("shekel") == "cur:ILS" &&
              Canon("ils") == "cur:ILS" &&
              Canon("₪") == "cur:ILS",
            "db0007d26: backlog canonical labels");
        Check(Canon("وون کره شمالی") == "cur:KPW" &&
              Canon("north korean won") == "cur:KPW" &&
              Canon("kpw") == "cur:KPW" &&
              Canon("وون کره جنوبی") == "cur:KRW" &&
              Canon("south korean won") == "cur:KRW" &&
              Canon("کینا پاپوآ") == "cur:PGK" &&
              Canon("کینا") == "cur:PGK" &&
              Canon("kina") == "cur:PGK" &&
              Canon("pgk") == "cur:PGK" &&
              Canon("لئون سیرالئون") == "cur:SLE" &&
              Canon("لئون") == "cur:SLE" &&
              Canon("leone") == "cur:SLE" &&
              Canon("sle") == "cur:SLE" &&
              Canon("لئون قدیم") == "cur:SLL" &&
              Canon("sll") == "cur:SLL",
            "db0007d26: fresh canonical labels");
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "گیلدر کارائیب")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "وون کره شمالی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "لئون")) != null &&
              AccountingSemantics.IsCurrencyChoice("xcg") &&
              AccountingSemantics.IsCurrencyChoice("bmd") &&
              AccountingSemantics.IsCurrencyChoice("svc") &&
              AccountingSemantics.IsCurrencyChoice("ils") &&
              AccountingSemantics.IsCurrencyChoice("kpw") &&
              AccountingSemantics.IsCurrencyChoice("pgk") &&
              AccountingSemantics.IsCurrencyChoice("sle") &&
              AccountingSemantics.IsCurrencyChoice("shekel") &&
              AccountingSemantics.IsCurrencyChoice("kina") &&
              AccountingSemantics.IsCurrencyChoice("leone"),
            "db0007d26: backlog/fresh choice splits");
        // All keep cents (ISO exponent 2).
        Check(Decimals("(دالر برمودا)") == 2 &&
              Decimals("(گیلدر کارائیب)") == 2 &&
              Decimals("(کولون السالوادور)") == 2 &&
              Decimals("(شیکل)") == 2 &&
              Decimals("(وون کره شمالی)") == 2 &&
              Decimals("(کینا)") == 2 &&
              Decimals("(لئون)") == 2 &&
              Decimals("(لئون قدیم)") == 2,
            "db0007d26: new currencies keep cents",
            Convert.ToString(Decimals("(شیکل)")));
    }

    private static void EnglishQualifiedCanonical()
    {
        // CNY/yen/won/tenge/somoni named a currency in
        // labels but canonicalised to nothing, splitting
        // یوان from CNY in one dimension.
        Check(Canon("یوان") == "cur:CNY" &&
              Canon("یوان چین") == "cur:CNY" &&
              Canon("رنمینبی") == "cur:CNY" &&
              Canon("yuan") == "cur:CNY" &&
              Canon("renminbi") == "cur:CNY" &&
              Canon("cny") == "cur:CNY" &&
              Canon("yen") == "cur:JPY" &&
              Canon("won") == "cur:KRW" &&
              Canon("tenge") == "cur:KZT" &&
              Canon("somoni") == "cur:TJS" &&
              Canon("koruna") == "cur:CZK" &&
              SameCodes("مبلغ (koruna)", "CZK"),
            "db0007d26: CNY/yen/won/tenge/somoni canonical",
            Convert.ToString(Canon("یوان")));
        // English qualified dollar/pound/rupee choices
        // split from their codes (Canadian dollar vs CAD).
        Check(Canon("canadian dollar") == "cur:CAD" &&
              Canon("australian dollar") == "cur:AUD" &&
              Canon("new zealand dollar") == "cur:NZD" &&
              Canon("hong kong dollar") == "cur:HKD" &&
              Canon("singapore dollar") == "cur:SGD" &&
              Canon("taiwan dollar") == "cur:TWD" &&
              Canon("jamaican dollar") == "cur:JMD" &&
              Canon("east caribbean dollar") == "cur:XCD" &&
              Canon("fijian dollar") == "cur:FJD" &&
              Canon("barbadian dollar") == "cur:BBD" &&
              Canon("bahamian dollar") == "cur:BSD" &&
              Canon("belize dollar") == "cur:BZD" &&
              Canon("brunei dollar") == "cur:BND" &&
              Canon("cayman islands dollar") == "cur:KYD" &&
              Canon("guyanese dollar") == "cur:GYD" &&
              Canon("liberian dollar") == "cur:LRD" &&
              Canon("namibian dollar") == "cur:NAD" &&
              Canon("solomon islands dollar") == "cur:SBD" &&
              Canon("surinamese dollar") == "cur:SRD" &&
              Canon("zimbabwe dollar") == "cur:ZWG" &&
              Canon("egyptian pound") == "cur:EGP" &&
              Canon("lebanese pound") == "cur:LBP" &&
              Canon("syrian pound") == "cur:SYP" &&
              Canon("sudanese pound") == "cur:SDG" &&
              Canon("south sudanese pound") == "cur:SSP" &&
              Canon("indian rupee") == "cur:INR" &&
              Canon("sri lankan rupee") == "cur:LKR" &&
              Canon("nepalese rupee") == "cur:NPR" &&
              Canon("mauritian rupee") == "cur:MUR" &&
              Canon("seychellois rupee") == "cur:SCR",
            "db0007d26: english dollar/pound/rupee canonical");
        // Rial is also spelled riyal (Saudi/Qatari riyal
        // named no currency at all); dinar/franc/krone/
        // peso/shilling/leu/manat/som qualified English
        // likewise split from codes.
        Check(Canon("saudi rial") == "cur:SAR" &&
              Canon("saudi riyal") == "cur:SAR" &&
              Canon("qatari riyal") == "cur:QAR" &&
              Canon("omani rial") == "cur:OMR" &&
              Canon("yemeni rial") == "cur:YER" &&
              Canon("iranian rial") == "cur:IRR" &&
              SameCodes("مبلغ (Saudi riyal)", "SAR") &&
              SameCodes("مبلغ (Qatari riyal)", "QAR") &&
              AccountingSemantics.IsCurrencyChoice("Saudi riyal") &&
              Canon("kuwaiti dinar") == "cur:KWD" &&
              Canon("bahraini dinar") == "cur:BHD" &&
              Canon("jordanian dinar") == "cur:JOD" &&
              Canon("iraqi dinar") == "cur:IQD" &&
              Canon("tunisian dinar") == "cur:TND" &&
              Canon("libyan dinar") == "cur:LYD" &&
              Canon("algerian dinar") == "cur:DZD" &&
              Canon("serbian dinar") == "cur:RSD" &&
              Canon("moroccan dirham") == "cur:MAD" &&
              Canon("swiss franc") == "cur:CHF" &&
              Canon("central african franc") == "cur:XAF" &&
              Canon("west african franc") == "cur:XOF" &&
              Canon("congolese franc") == "cur:CDF" &&
              Canon("swedish krona") == "cur:SEK" &&
              Canon("norwegian krone") == "cur:NOK" &&
              Canon("danish krone") == "cur:DKK" &&
              Canon("czech koruna") == "cur:CZK" &&
              Canon("icelandic krona") == "cur:ISK" &&
              Canon("mexican peso") == "cur:MXN" &&
              Canon("philippine peso") == "cur:PHP" &&
              Canon("chilean peso") == "cur:CLP" &&
              Canon("colombian peso") == "cur:COP" &&
              Canon("argentine peso") == "cur:ARS" &&
              Canon("kenyan shilling") == "cur:KES" &&
              Canon("ugandan shilling") == "cur:UGX" &&
              Canon("tanzanian shilling") == "cur:TZS" &&
              Canon("somali shilling") == "cur:SOS" &&
              Canon("romanian leu") == "cur:RON" &&
              Canon("moldovan leu") == "cur:MDL" &&
              Canon("azerbaijani manat") == "cur:AZN" &&
              Canon("turkmen manat") == "cur:TMT" &&
              Canon("uzbek som") == "cur:UZS" &&
              Canon("kyrgyz som") == "cur:KGS" &&
              Canon("belarusian ruble") == "cur:BYN" &&
              Canon("russian ruble") == "cur:RUB" &&
              Canon("turkish lira") == "cur:TRY",
            "db0007d26: english rial/dinar/franc/etc canonical",
            Codes("مبلغ (Saudi riyal)"));
        // Dari qualified spellings of the generic
        // currencies split the same way (دالر امریکا vs
        // USD), and bare English franc/krone/lira/ruble/
        // manat choices named no currency.
        Check(Canon("دالر امریکا") == "cur:USD" &&
              Canon("دالر آمریکا") == "cur:USD" &&
              Canon("ریال ایران") == "cur:IRR" &&
              Canon("درهم امارات") == "cur:AED" &&
              Canon("پوند انگلیس") == "cur:GBP" &&
              Canon("روپیه پاکستان") == "cur:PKR" &&
              Canon("فرانک سویس") == "cur:CHF" &&
              Canon("فرانک سوئیس") == "cur:CHF" &&
              Canon("روبل روسیه") == "cur:RUB" &&
              AccountingSemantics.IsCurrencyChoice("Swiss franc") &&
              AccountingSemantics.IsCurrencyChoice("krone") &&
              AccountingSemantics.IsCurrencyChoice("krona") &&
              AccountingSemantics.IsCurrencyChoice("lira") &&
              AccountingSemantics.IsCurrencyChoice("ruble") &&
              AccountingSemantics.IsCurrencyChoice("manat") &&
              AccountingSemantics.IsCurrencyChoice("yen") &&
              AccountingSemantics.IsCurrencyChoice("tenge"),
            "db0007d26: dari qualified + english bare choices",
            string.Join(",", new[]
            {
                Canon("دالر امریکا"), Canon("دالر آمریکا"),
                Canon("ریال ایران"), Canon("درهم امارات"),
                Canon("پوند انگلیس"), Canon("روپیه پاکستان"),
                Canon("فرانک سویس"), Canon("فرانک سوئیس"),
                Canon("روبل روسیه"),
                AccountingSemantics.IsCurrencyChoice(
                    "Swiss franc").ToString(),
                AccountingSemantics.IsCurrencyChoice(
                    "krone").ToString(),
                AccountingSemantics.IsCurrencyChoice(
                    "krona").ToString(),
                AccountingSemantics.IsCurrencyChoice(
                    "lira").ToString(),
                AccountingSemantics.IsCurrencyChoice(
                    "ruble").ToString(),
                AccountingSemantics.IsCurrencyChoice(
                    "manat").ToString(),
                AccountingSemantics.IsCurrencyChoice(
                    "yen").ToString(),
                AccountingSemantics.IsCurrencyChoice(
                    "tenge").ToString()
            }));
    }

    private static void StatusForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال",
                "بی‌اعتبار", "تقلبی", "جعلی", "شکسته", "پوسیده",
                "ناقص", "غیرمجاز", "قاچاق", "انصراف", "تقاعد",
                "انفکاک", "الغا", "الغاء", "ردصلاحیت",
                "سلب صلاحیت", "خلع", "فراری", "تلف‌شده",
                "مرده", "ازکارافتاده", "موقوف", "معطل",
                "درگذشته", "مرحوم", "مفقودالاثر", "دزدی",
                "عیب", "نقص", "ممنوعه", "قطع‌شده",
                "خارج از خدمت", "خارج از رده",
                "invalid", "ineligible", "unqualified",
                "counterfeit", "forged", "fake", "broken",
                "cracked", "rusted", "rotten", "incomplete",
                "unauthorized", "unauthorised", "contraband",
                "smuggled", "absconded", "fugitive", "ousted",
                "deposed", "lapsed", "defunct", "struck-off",
                "struck off", "deregistered", "inoperative",
                "unenforceable", "perished", "dead",
                "disconnected", "out of service",
                "disqualification", "exclusion", "eviction",
                "ban", "sanction", "forfeit", "separation",
                "انسداد", "اعسار", "قطع خدمت",
                "write-off", "default", "rescinded",
                "rescission", "dishonoured", "dishonored",
                "bounced", "laid off", "layoff",
                "non-performing", "nonperforming",
                "bad debt", "surrendered"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db0007d26: excluded-status noun forms fa/en",
            string.Join(",", field.Choices.Skip(1)
                .Where(c => !excluded.Contains(c))));
        // Traps stay counted: closed deal, overdue debt
        // (still owed), deadline/bank (dead/ban prefixes),
        // تلف telephone (only تلف‌شده perished counts).
        var traps = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "closed", "overdue", "deadline",
                "bank", "تلف", "تعطیل", "سوخت"
            }
        };
        var trapExcluded =
            AccountingSemantics.ExcludedValuesFor(traps);
        Check(trapExcluded.Length == 0,
            "db0007d26: status traps stay counted",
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

    private static void SubmitCapPaths()
    {
        // Segmenting by char cap only helps if append
        // accepts the combined plan: each segment submit
        // is already capped at MaxModelPlanChars, so the
        // combined bound is the checkpoint cap, not 60k.
        // (ExecutionPlan is not compiled into this harness.)
        string plan = Source("src", "OMNIX.Core", "Agent",
            "ExecutionPlan.cs");
        Check(plan.Contains("MaxCheckpointChars") &&
              !plan.Contains(
                  "Combined plan exceeds \" + maxChars"),
            "db0007d26: append combined cap is checkpoint cap");
        // A compiled plan whose total exceeds the
        // checkpoint cap can never append to completion;
        // the hint must route Word/PPT through verified
        // fresh segments instead. gold_shop sheet names
        // carry a suffix, so the base cap is 21, explained
        // up front instead of a raw sheet-name refusal.
        string playbooks = Source("src", "OMNIX.Core", "Agent",
            "OfficePlaybooks.cs");
        Check(playbooks.Contains("MaxCheckpointChars") &&
              playbooks.Contains("fresh") &&
              playbooks.Contains("21"),
            "db0007d26: playbook fresh-segment + gold_shop cap");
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
            "db0007d26: deck segment still shrinks",
            "segment=" + segment);
    }
}
