using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1737d25 (2026-12-25 17:37 Kabul, database/Word/PPT lane):
// backlog — BAM named no currency (bare مارک is a brand, bare
// "mark" a generic word, so qualifier-only like درام);
// MGA/MRU/STN (non-decimal subdivisions: ariary/ouguiya split
// in fifths, so 2-decimal storage keeps the 0.20 steps whole-
// unit rounding would lose) and AOA/MZN/ZMW named none either.
// Bare کواچا/kwacha is Zambia AND Malawi, ambiguous like پزو:
// qualified زامبیا is ZMW, bare is its own KWACHA. Fresh hunt:
// destroyed/burnt/quarantined/recalled/condemned status and
// the concatenated ـشده / adjective ـی status typings
// (مسدودشده، توقیفی) that prefix+boundary matching missed.
// COM unprovable here.
internal static class BughuntDb1737d25Tests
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
        Check(SameCodes("مبلغ (مارک بوسنیا)", "BAM") &&
              SameCodes("Amount (Bosnia convertible mark)", "BAM") &&
              SameCodes("Amount (convertible mark)", "BAM") &&
              SameCodes("مبلغ (BAM)", "BAM"),
            "db1737d25: Bosnia convertible mark BAM",
            Codes("مبلغ (مارک بوسنیا)"));
        // Bare مارک is a brand and bare "mark" a generic word:
        // neither is a currency, in headings or choices.
        Check(SameCodes("مارک موبایل") &&
              SameCodes("Amount (mark)") &&
              !AccountingSemantics.IsCurrencyChoice("مارک") &&
              !AccountingSemantics.IsCurrencyChoice("mark") &&
              AccountingSemantics.IsCurrencyChoice("مارک بوسنیا") &&
              AccountingSemantics.IsCurrencyChoice("convertible mark") &&
              AccountingSemantics.IsCurrencyChoice("bam"),
            "db1737d25: brand/mark are not currencies",
            Codes("مارک موبایل"));
        Check(SameCodes("مبلغ (آریاری ماداگاسکار)", "MGA") &&
              SameCodes("مبلغ (آریاری)", "MGA") &&
              SameCodes("Amount (Malagasy ariary)", "MGA") &&
              SameCodes("مبلغ (MGA)", "MGA"),
            "db1737d25: Malagasy ariary MGA",
            Codes("مبلغ (آریاری)"));
        Check(SameCodes("مبلغ (اوگویا موریتانی)", "MRU") &&
              SameCodes("مبلغ (اوگویا)", "MRU") &&
              SameCodes("Amount (Mauritanian ouguiya)", "MRU") &&
              SameCodes("مبلغ (MRU)", "MRU"),
            "db1737d25: Mauritanian ouguiya MRU",
            Codes("مبلغ (اوگویا)"));
        Check(SameCodes("مبلغ (دوبرا سائوتومه)", "STN") &&
              SameCodes("مبلغ (دوبرا)", "STN") &&
              SameCodes("Amount (Sao Tome dobra)", "STN") &&
              SameCodes("مبلغ (STN)", "STN"),
            "db1737d25: Sao Tome dobra STN",
            Codes("مبلغ (دوبرا)"));
        Check(SameCodes("مبلغ (کوانزا آنگولا)", "AOA") &&
              SameCodes("مبلغ (کوانزا)", "AOA") &&
              SameCodes("Amount (Angolan kwanza)", "AOA") &&
              SameCodes("مبلغ (AOA)", "AOA"),
            "db1737d25: Angolan kwanza AOA",
            Codes("مبلغ (کوانزا)"));
        Check(SameCodes("مبلغ (متیکال موزامبیک)", "MZN") &&
              SameCodes("مبلغ (متیکال)", "MZN") &&
              SameCodes("Amount (Mozambican metical)", "MZN") &&
              SameCodes("مبلغ (MZN)", "MZN"),
            "db1737d25: Mozambican metical MZN",
            Codes("مبلغ (متیکال)"));
        // Bare کواچا/kwacha is Zambia and Malawi: qualified
        // زامبیا is ZMW, the bare word its own KWACHA, and a
        // mixed heading keeps both parts.
        Check(SameCodes("مبلغ (کواچا زامبیا)", "ZMW") &&
              SameCodes("Amount (Zambian kwacha)", "ZMW") &&
              SameCodes("مبلغ (ZMW)", "ZMW") &&
              SameCodes("مبلغ (کواچا)", "KWACHA") &&
              SameCodes("مبلغ (کواچا زامبیا و کواچا)",
                  "ZMW", "KWACHA"),
            "db1737d25: Zambian kwacha ZMW, bare KWACHA",
            Codes("مبلغ (کواچا زامبیا و کواچا)"));
        Check(SameCodes("مبلغ (آریاری و اوگویا)", "MGA", "MRU") &&
              SameCodes("مبلغ (کوانزا و کواچا زامبیا)",
                  "AOA", "ZMW"),
            "db1737d25: mixed backlog headings",
            Codes("مبلغ (آریاری و اوگویا)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "مارک بوسنیا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "آریاری")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "کواچا زامبیا")) != null &&
              AccountingSemantics.IsCurrencyChoice("اوگویا") &&
              AccountingSemantics.IsCurrencyChoice("دوبرا") &&
              AccountingSemantics.IsCurrencyChoice("کوانزا") &&
              AccountingSemantics.IsCurrencyChoice("متیکال") &&
              AccountingSemantics.IsCurrencyChoice("کواچا"),
            "db1737d25: AFN/BAM, AFN/MGA, AFN/ZMW split");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "مارک بوسنیا") == "cur:BAM" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "convertible mark") == "cur:BAM" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "bam") == "cur:BAM" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "آریاری") == "cur:MGA" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ariary") == "cur:MGA" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "اوگویا") == "cur:MRU" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ouguiya") == "cur:MRU" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دوبرا") == "cur:STN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "dobra") == "cur:STN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کوانزا") == "cur:AOA" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "kwanza") == "cur:AOA" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "متیکال") == "cur:MZN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "metical") == "cur:MZN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کواچا زامبیا") == "cur:ZMW" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "zmw") == "cur:ZMW" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کواچا") == "cur:KWACHA" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "kwacha") == "cur:KWACHA" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "مارک") == null &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mark") == null,
            "db1737d25: backlog canonical labels, brand null");
        // ISO minor units are 2 for all seven; MGA/MRU fifths
        // (0.20 steps) survive 2-decimal storage, whole-unit
        // rounding would lose them.
        Check(Decimals("(مارک بوسنیا)") == 2 &&
              Decimals("(آریاری)") == 2 &&
              Decimals("(اوگویا)") == 2 &&
              Decimals("(دوبرا)") == 2 &&
              Decimals("(کوانزا)") == 2 &&
              Decimals("(متیکال)") == 2 &&
              Decimals("(کواچا زامبیا)") == 2 &&
              Decimals("(کواچا)") == 2,
            "db1737d25: BAM/MGA/MRU/STN/AOA/MZN/ZMW keep cents",
            Convert.ToString(Decimals("(آریاری)")) + "/" +
            Convert.ToString(Decimals("(کواچا زامبیا)")));
        Check(Format("مبلغ (آریاری)") != null &&
              Format("مبلغ (آریاری)").Contains(".00") &&
              Format("مبلغ (مارک بوسنیا)") != null &&
              Format("مبلغ (مارک بوسنیا)").Contains(".00"),
            "db1737d25: MGA/BAM display cents",
            Format("مبلغ (آریاری)"));
    }

    private static void StatusVocabulary()
    {
        // Destroyed/burnt/quarantined/recalled/condemned goods
        // entered money totals while ضایع/فاسد/spoiled were
        // excluded. Bare سوخت is fuel; سوخته is burnt goods.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "سالم", "موجود", "نابودشده", "نابود",
                "سوخته", "قرنطینه", "فراخوان‌شده", "تحریم‌شده",
                "غیرقابل فروش", "غیرقابل ترمیم",
                "destroyed", "burnt", "burned", "quarantined",
                "recalled", "condemned", "unsellable"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("نابودشده") &&
              excluded.Contains("نابود") &&
              excluded.Contains("سوخته") &&
              excluded.Contains("قرنطینه") &&
              excluded.Contains("فراخوان‌شده") &&
              excluded.Contains("تحریم‌شده") &&
              excluded.Contains("غیرقابل فروش") &&
              excluded.Contains("غیرقابل ترمیم") &&
              excluded.Contains("destroyed") &&
              excluded.Contains("burnt") &&
              excluded.Contains("burned") &&
              excluded.Contains("quarantined") &&
              excluded.Contains("recalled") &&
              excluded.Contains("condemned") &&
              excluded.Contains("unsellable") &&
              !excluded.Contains("فعال") &&
              !excluded.Contains("سالم") &&
              !excluded.Contains("موجود"),
            "db1737d25: Dari destroyed/burnt/quarantined excluded",
            string.Join(",", excluded));
        // Concatenated ـشده and adjective ـی typings of already-
        // excluded stems: prefix+boundary matching missed them,
        // so مسدودشده accounts and توقیفی assets entered totals
        // while مسدود/توقیف were excluded.
        var typed = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "مسدودشده", "توقیفشده", "ضبطشده",
                "منقضیشده", "فاسدشده", "سرقتشده", "معلقشده",
                "توقیفی", "اخراجی", "منفکی", "مصادره‌ای"
            }
        };
        var typedExcluded =
            AccountingSemantics.ExcludedValuesFor(typed);
        Check(typedExcluded.Contains("مسدودشده") &&
              typedExcluded.Contains("توقیفشده") &&
              typedExcluded.Contains("ضبطشده") &&
              typedExcluded.Contains("منقضیشده") &&
              typedExcluded.Contains("فاسدشده") &&
              typedExcluded.Contains("سرقتشده") &&
              typedExcluded.Contains("معلقشده") &&
              typedExcluded.Contains("توقیفی") &&
              typedExcluded.Contains("اخراجی") &&
              typedExcluded.Contains("منفکی") &&
              typedExcluded.Contains("مصادره‌ای") &&
              !typedExcluded.Contains("فعال"),
            "db1737d25: concatenated/adjective status typings",
            string.Join(",", typedExcluded));
    }
}
