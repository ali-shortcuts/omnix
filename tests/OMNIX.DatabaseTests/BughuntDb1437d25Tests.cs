using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1437d25 (2026-12-25 14:37 Kabul, database/Word/PPT lane):
// 14:07 backlog — (1) فرانک آفریقای مرکزی/غربی (XAF/XOF)
// collapsed under CHF; (2) درام ارمنستان (AMD) named no
// currency (bare درام must stay unmatched: درآمد); (3) mixed
// «دینار کویت و دینار» read KWD only, the bare دینار part lost.
// Fresh: کرون family unrecognised/collapsing, whole-unit
// currencies (JPY/XAF/XOF/ISK) displayed with .00 while stored
// rounding is whole, Dari dismissed/bankrupt/dissolved status
// vocabulary. COM itself is unprovable on Linux.
internal static class BughuntDb1437d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        CfaFrancs();
        ArmenianDram();
        MixedBareQualified();
        KroneFamily();
        WholeUnitDisplay();
        StatusVocabulary();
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

    private static DbEntity MoneyEntity(string label)
    {
        return new DbEntity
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
    }

    private static int? Decimals(string label)
    {
        var e = MoneyEntity(label);
        return AccountingSemantics.MoneyDecimals(e, e.Field("total"));
    }

    private static void CfaFrancs()
    {
        Check(SameCodes("مبلغ (فرانک آفریقای مرکزی)", "XAF"),
            "db1437d25: Central African franc is XAF, not CHF",
            Codes("مبلغ (فرانک آفریقای مرکزی)"));
        Check(SameCodes("مبلغ (فرانک آفریقای غربی)", "XOF"),
            "db1437d25: West African franc is XOF, not CHF",
            Codes("مبلغ (فرانک آفریقای غربی)"));
        // Arabic-keyboard spellings fold to the same words.
        Check(SameCodes("مبلغ (فرانك آفريقاي غربي)", "XOF"),
            "db1437d25: Arabic-fold XOF recognised",
            Codes("مبلغ (فرانك آفريقاي غربي)"));
        Check(SameCodes("مبلغ (فرانک سوئیس)", "CHF") &&
              SameCodes("مبلغ (فرانک)", "CHF"),
            "db1437d25: Swiss/bare franc stays CHF",
            Codes("مبلغ (فرانک سوئیس)"));
        Check(SameCodes(
                "مبلغ (فرانک آفریقای مرکزی و فرانک آفریقای غربی)",
                "XAF", "XOF"),
            "db1437d25: XAF+XOF heading names no CHF",
            Codes("مبلغ (فرانک آفریقای مرکزی و فرانک آفریقای غربی)"));
        Check(SameCodes("مبلغ (فرانک آفریقای غربی و فرانک)",
                "XOF", "CHF"),
            "db1437d25: qualified+bare franc keeps both",
            Codes("مبلغ (فرانک آفریقای غربی و فرانک)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "فرانک", "فرانک آفریقای غربی")) != null,
            "db1437d25: CHF/XOF choice splits totals");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "فرانک آفریقای مرکزی") ==
              AccountingSemantics.CanonicalDimensionChoice("xaf") &&
              AccountingSemantics.CanonicalDimensionChoice(
                "فرانک آفریقای مرکزی") !=
              AccountingSemantics.CanonicalDimensionChoice("فرانک"),
            "db1437d25: XAF synonym, not CHF synonym");
        Check(AccountingSemantics.IsCurrencyChoice(
                "فرانک آفریقای غربی"),
            "db1437d25: XOF choice is a currency choice");
        // ISO minor unit 0 for both CFA francs.
        Check(Decimals("(فرانک آفریقای غربی)") == 0,
            "db1437d25: XOF total whole units",
            Convert.ToString(Decimals("(فرانک آفریقای غربی)")));
    }

    private static void ArmenianDram()
    {
        Check(SameCodes("مبلغ (درام ارمنستان)", "AMD"),
            "db1437d25: Armenian dram is AMD",
            Codes("مبلغ (درام ارمنستان)"));
        Check(SameCodes("مبلغ (درام ارمنی)", "AMD") &&
              SameCodes("Amount (Armenian dram)", "AMD") &&
              SameCodes("مبلغ (AMD)", "AMD"),
            "db1437d25: AMD adjective/en/code forms");
        // Qualifier-only: bare درام is a substring of درآمد
        // (income) after folding, so neither may name AMD.
        Check(SameCodes("مبلغ درآمد") &&
              SameCodes("مبلغ (درام)"),
            "db1437d25: درآمد/bare درام name no currency",
            Codes("مبلغ درآمد") + "/" + Codes("مبلغ (درام)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "درام ارمنستان")) != null,
            "db1437d25: AFN/AMD choice splits totals");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "درام ارمنستان") ==
              AccountingSemantics.CanonicalDimensionChoice("amd"),
            "db1437d25: AMD synonym canonical");
        Check(AccountingSemantics.IsCurrencyChoice("درام ارمنستان") &&
              !AccountingSemantics.IsCurrencyChoice("درآمد"),
            "db1437d25: AMD choice yes, درآمد choice no");
        Check(Decimals("(درام ارمنستان)") == 2,
            "db1437d25: AMD total keeps luma cents",
            Convert.ToString(Decimals("(درام ارمنستان)")));
    }

    private static void MixedBareQualified()
    {
        // A heading naming a qualified variant AND the bare word
        // spans two currencies; the bare part was spoken for by
        // the qualified one and silently dropped.
        Check(SameCodes("مبلغ (دینار کویت و دینار)", "KWD", "DINAR"),
            "db1437d25: دینار کویت و دینار keeps bare DINAR",
            Codes("مبلغ (دینار کویت و دینار)"));
        Check(SameCodes("مبلغ (دینار و دینار کویت)", "KWD", "DINAR"),
            "db1437d25: bare-first dinar mix keeps both",
            Codes("مبلغ (دینار و دینار کویت)"));
        Check(SameCodes("مبلغ (دینار کویت و دینار بحرین)",
                "KWD", "BHD"),
            "db1437d25: two qualified dinars name no bare DINAR",
            Codes("مبلغ (دینار کویت و دینار بحرین)"));
        Check(SameCodes("مبلغ (دینار کویت)", "KWD"),
            "db1437d25: single qualified dinar stays KWD only");
        Check(SameCodes("مبلغ (ریال سعودی و ریال)", "SAR", "IRR"),
            "db1437d25: ریال سعودی و ریال keeps IRR",
            Codes("مبلغ (ریال سعودی و ریال)"));
        Check(SameCodes("مبلغ (دالر کانادا و دالر)", "CAD", "USD"),
            "db1437d25: دالر کانادا و دالر keeps USD",
            Codes("مبلغ (دالر کانادا و دالر)"));
        Check(SameCodes("مبلغ (پوند لبنان و پوند)", "LBP", "GBP"),
            "db1437d25: پوند لبنان و پوند keeps GBP",
            Codes("مبلغ (پوند لبنان و پوند)"));
        Check(SameCodes("مبلغ (لیره لبنان و لیره)", "LBP", "TRY"),
            "db1437d25: لیره لبنان و لیره keeps TRY",
            Codes("مبلغ (لیره لبنان و لیره)"));
        Check(SameCodes("مبلغ (روپیه هند و روپیه)", "INR", "PKR"),
            "db1437d25: روپیه هند و روپیه keeps PKR",
            Codes("مبلغ (روپیه هند و روپیه)"));
        Check(SameCodes("مبلغ (درهم مراکش و درهم)", "MAD", "AED"),
            "db1437d25: درهم مراکش و درهم keeps AED",
            Codes("مبلغ (درهم مراکش و درهم)"));
        Check(SameCodes("مبلغ (منات آذربایجان و منات)",
                "AZN", "MANAT"),
            "db1437d25: منات آذربایجان و منات keeps MANAT",
            Codes("مبلغ (منات آذربایجان و منات)"));
        // Repeated qualified phrase is still one currency.
        Check(SameCodes("مبلغ دینار کویت (دینار کویت)", "KWD"),
            "db1437d25: repeated qualified dinar stays KWD only",
            Codes("مبلغ دینار کویت (دینار کویت)"));
    }

    private static void KroneFamily()
    {
        Check(SameCodes("مبلغ (کرون سوئد)", "SEK") &&
              SameCodes("مبلغ (کرون نروژ)", "NOK") &&
              SameCodes("مبلغ (کرون دانمارک)", "DKK"),
            "db1437d25: Swedish/Norwegian/Danish krone",
            Codes("مبلغ (کرون سوئد)"));
        Check(SameCodes("مبلغ (کرون چک)", "CZK") &&
              SameCodes("مبلغ (کرون ایسلند)", "ISK"),
            "db1437d25: Czech/Icelandic krona");
        Check(SameCodes("مبلغ (کرون)", "KRONE"),
            "db1437d25: bare کرون is ambiguous KRONE",
            Codes("مبلغ (کرون)"));
        Check(SameCodes("مبلغ (کرون سوئد و کرون)", "SEK", "KRONE"),
            "db1437d25: qualified+bare krone keeps both",
            Codes("مبلغ (کرون سوئد و کرون)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "کرون سوئد")) != null &&
              AccountingSemantics.IsCurrencyChoice("کرون"),
            "db1437d25: AFN/SEK splits, کرون is currency choice");
        // Canonical switch labels must be FoldFa spellings
        // (آ->ا, ئ->ی): منات آذربایجان/کرون سوئد never matched.
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "منات آذربایجان") == "cur:AZN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کرون سوئد") == "cur:SEK",
            "db1437d25: folded canonical labels match");
        Check(Decimals("(کرون سوئد)") == 2 &&
              Decimals("(کرون ایسلند)") == 0,
            "db1437d25: SEK cents, ISK whole units",
            Convert.ToString(Decimals("(کرون سوئد)")) + "/" +
            Convert.ToString(Decimals("(کرون ایسلند)")));
    }

    private static void WholeUnitDisplay()
    {
        // Stored rounding is whole for JPY/XAF/XOF/ISK, but the
        // display format was plain decimal: lines showed .00
        // fractions the stored values can never hold.
        var spec = new DatabaseSpec { Language = "fa" };
        Func<string, string> format = label =>
            DesignSystem.NumberFormatFor(spec, new DbField
            {
                Key = "amount", Label = label, Type = "money"
            });
        Check(format("مبلغ (ین ژاپن)") != null &&
              !format("مبلغ (ین ژاپن)").Contains(".00"),
            "db1437d25: JPY display has no decimals",
            format("مبلغ (ین ژاپن)"));
        Check(format("مبلغ (فرانک آفریقای غربی)") != null &&
              !format("مبلغ (فرانک آفریقای غربی)").Contains(".00"),
            "db1437d25: XOF display has no decimals",
            format("مبلغ (فرانک آفریقای غربی)"));
        Check(format("مبلغ (کرون ایسلند)") != null &&
              !format("مبلغ (کرون ایسلند)").Contains(".00"),
            "db1437d25: ISK display has no decimals",
            format("مبلغ (کرون ایسلند)"));
        string split = DesignSystem.MoneyFormatForCurrency(
            spec, "فرانک آفریقای غربی");
        Check(split != null && !split.Contains(".00"),
            "db1437d25: XOF split format whole units", split);
        // Cents currencies keep their decimals.
        Check(format("مبلغ (کرون سوئد)") != null &&
              format("مبلغ (کرون سوئد)").Contains(".00"),
            "db1437d25: SEK display keeps decimals",
            format("مبلغ (کرون سوئد)"));
    }

    private static void StatusVocabulary()
    {
        // Dismissed / bankrupt / dissolved / deceased rows
        // entered money totals while منفک/برکنار were excluded.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "اخراج‌شده", "اخراج", "معزول", "ورشکسته",
                "ورشکست", "منحل‌شده", "متوفی",
                "dismissed", "bankrupt", "dissolved", "deceased",
                "expelled"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("اخراج‌شده") &&
              excluded.Contains("اخراج") &&
              excluded.Contains("معزول") &&
              excluded.Contains("ورشکسته") &&
              excluded.Contains("ورشکست") &&
              excluded.Contains("منحل‌شده") &&
              excluded.Contains("متوفی") &&
              excluded.Contains("dismissed") &&
              excluded.Contains("bankrupt") &&
              excluded.Contains("dissolved") &&
              excluded.Contains("deceased") &&
              excluded.Contains("expelled") &&
              !excluded.Contains("فعال"),
            "db1437d25: Dari dismissed/bankrupt/dissolved excluded",
            string.Join(",", excluded));
    }
}
