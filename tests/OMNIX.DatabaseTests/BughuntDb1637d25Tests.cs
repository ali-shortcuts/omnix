using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1637d25 (2026-12-25 16:37 Kabul, database/Word/PPT lane):
// backlog — ZAR/THB/VND/MYR/IDR/UAH/HUF/PLN/BGN named no
// currency at all (IDR collapsed into PKR via bare روپیه).
// رند/بات/لف hide inside برند/ارتباط/تلفن, so qualifier-only
// in choice matching like درام. Fresh hunt: Dari seized /
// expired / spoiled status vocabulary. COM unprovable here.
internal static class BughuntDb1637d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        BacklogCurrencies();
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

    private static string Format(string label)
    {
        var spec = new DatabaseSpec { Language = "fa" };
        return DesignSystem.NumberFormatFor(spec, new DbField
        {
            Key = "amount", Label = label, Type = "money"
        });
    }

    private static void BacklogCurrencies()
    {
        Check(SameCodes("مبلغ (رند آفریقای جنوبی)", "ZAR") &&
              SameCodes("Amount (South African rand)", "ZAR") &&
              SameCodes("مبلغ (ZAR)", "ZAR"),
            "db1637d25: South African rand ZAR",
            Codes("مبلغ (رند آفریقای جنوبی)"));
        Check(SameCodes("مبلغ (بات تایلند)", "THB") &&
              SameCodes("Amount (Thai baht)", "THB") &&
              SameCodes("مبلغ (฿)", "THB"),
            "db1637d25: Thai baht THB + symbol",
            Codes("مبلغ (بات تایلند)"));
        Check(SameCodes("مبلغ (دونگ ویتنام)", "VND") &&
              SameCodes("Amount (Vietnamese dong)", "VND") &&
              SameCodes("مبلغ (₫)", "VND"),
            "db1637d25: Vietnamese dong VND + symbol",
            Codes("مبلغ (دونگ ویتنام)"));
        Check(SameCodes("مبلغ (رینگیت مالیزیا)", "MYR") &&
              SameCodes("Amount (Malaysian ringgit)", "MYR") &&
              SameCodes("مبلغ (MYR)", "MYR"),
            "db1637d25: Malaysian ringgit MYR",
            Codes("مبلغ (رینگیت مالیزیا)"));
        // روپیه اندونزیا collapsed into PKR (bare روپیه rule).
        Check(SameCodes("مبلغ (روپیه اندونزیا)", "IDR") &&
              SameCodes("Amount (Indonesian rupiah)", "IDR") &&
              SameCodes("مبلغ (IDR)", "IDR"),
            "db1637d25: Indonesian rupiah IDR not PKR",
            Codes("مبلغ (روپیه اندونزیا)"));
        Check(SameCodes("مبلغ (روپیه اندونزیا و روپیه)",
                  "IDR", "PKR") &&
              SameCodes("مبلغ (روپیه)", "PKR"),
            "db1637d25: mixed IDR + bare rupee keeps PKR part",
            Codes("مبلغ (روپیه اندونزیا و روپیه)"));
        Check(SameCodes("مبلغ (گریونا اوکراین)", "UAH") &&
              SameCodes("Amount (Ukrainian hryvnia)", "UAH") &&
              SameCodes("مبلغ (₴)", "UAH"),
            "db1637d25: Ukrainian hryvnia UAH + symbol",
            Codes("مبلغ (گریونا اوکراین)"));
        Check(SameCodes("مبلغ (فورینت مجارستان)", "HUF") &&
              SameCodes("Amount (Hungarian forint)", "HUF") &&
              SameCodes("مبلغ (HUF)", "HUF"),
            "db1637d25: Hungarian forint HUF",
            Codes("مبلغ (فورینت مجارستان)"));
        Check(SameCodes("مبلغ (زلوتی پولند)", "PLN") &&
              SameCodes("Amount (Polish zloty)", "PLN") &&
              SameCodes("مبلغ (zł)", "PLN"),
            "db1637d25: Polish zloty PLN + symbol",
            Codes("مبلغ (زلوتی پولند)"));
        Check(SameCodes("مبلغ (لف بلغاریا)", "BGN") &&
              SameCodes("Amount (Bulgarian lev)", "BGN") &&
              SameCodes("مبلغ (BGN)", "BGN"),
            "db1637d25: Bulgarian lev BGN",
            Codes("مبلغ (لف بلغاریا)"));
        // برند/ارتباط/تلفن contain رند/بات/لف as substrings:
        // never currencies, in headings or choices.
        Check(SameCodes("مبلغ برند") &&
              SameCodes("هزینه ارتباط") &&
              SameCodes("مبلغ تلفن") &&
              !AccountingSemantics.IsCurrencyChoice("برند") &&
              !AccountingSemantics.IsCurrencyChoice("ارتباط") &&
              !AccountingSemantics.IsCurrencyChoice("تلفن") &&
              AccountingSemantics.IsCurrencyChoice(
                  "رند آفریقای جنوبی") &&
              AccountingSemantics.IsCurrencyChoice("بات تایلند") &&
              AccountingSemantics.IsCurrencyChoice("لف بلغاریا"),
            "db1637d25: برند/ارتباط/تلفن are not currencies",
            Codes("مبلغ برند"));
        Check(SameCodes("مبلغ (رند و بات)", "ZAR", "THB"),
            "db1637d25: mixed rand + baht heading",
            Codes("مبلغ (رند و بات)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "رند آفریقای جنوبی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "روپیه اندونزیا")) != null &&
              AccountingSemantics.IsCurrencyChoice("رینگیت") &&
              AccountingSemantics.IsCurrencyChoice("فورینت") &&
              AccountingSemantics.IsCurrencyChoice("زلوتی") &&
              AccountingSemantics.IsCurrencyChoice("گریونا"),
            "db1637d25: AFN/ZAR and AFN/IDR split, safe names");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "رند آفریقای جنوبی") == "cur:ZAR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "بات") == "cur:THB" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دونگ ویتنام") == "cur:VND" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "رینگیت") == "cur:MYR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "روپیه اندونزیا") == "cur:IDR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "گریونا") == "cur:UAH" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "فورینت") == "cur:HUF" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "زلوتی") == "cur:PLN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لف بلغاریا") == "cur:BGN",
            "db1637d25: backlog canonical labels");
        // ISO minor units: VND 0, the other eight 2.
        Check(Decimals("(دونگ ویتنام)") == 0 &&
              Decimals("(رند آفریقای جنوبی)") == 2 &&
              Decimals("(بات تایلند)") == 2 &&
              Decimals("(رینگیت مالیزیا)") == 2 &&
              Decimals("(روپیه اندونزیا)") == 2,
            "db1637d25: VND whole units, ZAR/THB/MYR/IDR cents",
            Convert.ToString(Decimals("(دونگ ویتنام)")) + "/" +
            Convert.ToString(Decimals("(بات تایلند)")));
        Check(Decimals("(گریونا اوکراین)") == 2 &&
              Decimals("(فورینت مجارستان)") == 2 &&
              Decimals("(زلوتی پولند)") == 2 &&
              Decimals("(لف بلغاریا)") == 2,
            "db1637d25: UAH/HUF/PLN/BGN keep cents",
            Convert.ToString(Decimals("(زلوتی پولند)")));
        Check(Format("مبلغ (دونگ ویتنام)") != null &&
              !Format("مبلغ (دونگ ویتنام)").Contains(".00") &&
              Format("مبلغ (بات تایلند)") != null &&
              Format("مبلغ (بات تایلند)").Contains(".00"),
            "db1637d25: VND display whole, THB keeps decimals",
            Format("مبلغ (دونگ ویتنام)"));
    }

    private static void StatusVocabulary()
    {
        // Seized/confiscated assets, expired documents and
        // spoiled goods entered money totals while مسدود/
        // ضایع/expired were excluded.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "جاری", "توقیف‌شده", "ضبط‌شده",
                "مصادره‌شده", "منقضی‌شده", "فاسد",
                "seized", "confiscated", "impounded", "spoiled"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("توقیف‌شده") &&
              excluded.Contains("ضبط‌شده") &&
              excluded.Contains("مصادره‌شده") &&
              excluded.Contains("منقضی‌شده") &&
              excluded.Contains("فاسد") &&
              excluded.Contains("seized") &&
              excluded.Contains("confiscated") &&
              excluded.Contains("impounded") &&
              excluded.Contains("spoiled") &&
              !excluded.Contains("فعال") &&
              !excluded.Contains("جاری"),
            "db1637d25: Dari seized/expired/spoiled status excluded",
            string.Join(",", excluded));
    }
}
