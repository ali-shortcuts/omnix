using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1707d25 (2026-12-25 17:07 Kabul, database/Word/PPT lane):
// backlog — GEL/ALL named no currency, MKD/RSD collapsed into
// generic DINAR, BYN into RUB. Bare لاری is a truck and bare
// لک a spot/lakh in Dari, and the code ALL is the English
// word "all", so all three are qualifier/case-only. Fresh
// hunt: Dari lost/stolen/damaged/defective/abandoned status
// vocabulary. COM unprovable here.
internal static class BughuntDb1707d25Tests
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
        Check(SameCodes("مبلغ (لاری گرجستان)", "GEL") &&
              SameCodes("Amount (Georgian lari)", "GEL") &&
              SameCodes("مبلغ (GEL)", "GEL") &&
              SameCodes("مبلغ (₾)", "GEL"),
            "db1707d25: Georgian lari GEL + symbol",
            Codes("مبلغ (لاری گرجستان)"));
        Check(SameCodes("مبلغ (لک آلبانی)", "ALL") &&
              SameCodes("Amount (Albanian lek)", "ALL") &&
              SameCodes("مبلغ (ALL)", "ALL"),
            "db1707d25: Albanian lek ALL",
            Codes("مبلغ (لک آلبانی)"));
        // دینار مقدونیه/صربستان collapsed into generic DINAR
        // (3-decimal) under the bare دینار rule.
        Check(SameCodes("مبلغ (دینار مقدونیه شمالی)", "MKD") &&
              SameCodes("Amount (North Macedonian denar)", "MKD") &&
              SameCodes("مبلغ (MKD)", "MKD"),
            "db1707d25: Macedonian denar MKD not DINAR",
            Codes("مبلغ (دینار مقدونیه شمالی)"));
        Check(SameCodes("مبلغ (دینار صربستان)", "RSD") &&
              SameCodes("Amount (Serbian dinar)", "RSD") &&
              SameCodes("مبلغ (RSD)", "RSD"),
            "db1707d25: Serbian dinar RSD not DINAR",
            Codes("مبلغ (دینار صربستان)"));
        Check(SameCodes("مبلغ (دینار مقدونیه و دینار)",
                  "MKD", "DINAR") &&
              SameCodes("مبلغ (دینار صربستان و دینار)",
                  "RSD", "DINAR") &&
              SameCodes("مبلغ (دینار)", "DINAR"),
            "db1707d25: mixed MKD/RSD + bare dinar keeps DINAR",
            Codes("مبلغ (دینار مقدونیه و دینار)"));
        // روبل بلاروس collapsed into RUB under the bare روبل rule.
        Check(SameCodes("مبلغ (روبل بلاروس)", "BYN") &&
              SameCodes("Amount (Belarusian ruble)", "BYN") &&
              SameCodes("مبلغ (BYN)", "BYN"),
            "db1707d25: Belarusian ruble BYN not RUB",
            Codes("مبلغ (روبل بلاروس)"));
        Check(SameCodes("مبلغ (روبل بلاروس و روبل)", "BYN", "RUB") &&
              SameCodes("مبلغ (روبل)", "RUB"),
            "db1707d25: mixed BYN + bare ruble keeps RUB part",
            Codes("مبلغ (روبل بلاروس و روبل)"));
        // Bare لاری is a truck, bare لک a spot/lakh, and "all"
        // is an English word: none is a currency, in headings
        // or choices. Only the qualified/cased forms count.
        Check(SameCodes("هزینه لاری") &&
              SameCodes("مبلغ لک") &&
              SameCodes("Amount (all)") &&
              SameCodes("Total all items") &&
              !AccountingSemantics.IsCurrencyChoice("لاری") &&
              !AccountingSemantics.IsCurrencyChoice("لک") &&
              !AccountingSemantics.IsCurrencyChoice("all") &&
              AccountingSemantics.IsCurrencyChoice("لاری گرجستان") &&
              AccountingSemantics.IsCurrencyChoice("لک آلبانی") &&
              AccountingSemantics.IsCurrencyChoice("ALL") &&
              AccountingSemantics.IsCurrencyChoice("lari") &&
              AccountingSemantics.IsCurrencyChoice("lek"),
            "db1707d25: truck/spot/all are not currencies",
            Codes("هزینه لاری") + "/" + Codes("Amount (all)"));
        Check(SameCodes("مبلغ (لاری گرجستان و لک آلبانی)",
                  "GEL", "ALL"),
            "db1707d25: mixed lari + lek heading",
            Codes("مبلغ (لاری گرجستان و لک آلبانی)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "لاری گرجستان")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "لک آلبانی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "دینار مقدونیه")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "روبل بلاروس")) != null &&
              AccountingSemantics.IsCurrencyChoice("دینار صربستان") &&
              AccountingSemantics.IsCurrencyChoice("byn"),
            "db1707d25: AFN/GEL, AFN/ALL, AFN/MKD, AFN/BYN split");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "لاری گرجستان") == "cur:GEL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "lari") == "cur:GEL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "₾") == "cur:GEL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لک آلبانی") == "cur:ALL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "lek") == "cur:ALL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ALL") == "cur:ALL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دینار مقدونیه") == "cur:MKD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "denar") == "cur:MKD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دینار صربستان") == "cur:RSD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "روبل بلاروس") == "cur:BYN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لاری") == null &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لک") == null &&
              AccountingSemantics.CanonicalDimensionChoice(
                "all") == null,
            "db1707d25: backlog canonical labels, bare traps null");
        // ISO minor units: all five are 2 (MKD/RSD are NOT the
        // 3-decimal generic DINAR).
        Check(Decimals("(لاری گرجستان)") == 2 &&
              Decimals("(لک آلبانی)") == 2 &&
              Decimals("(دینار مقدونیه)") == 2 &&
              Decimals("(دینار صربستان)") == 2 &&
              Decimals("(روبل بلاروس)") == 2,
            "db1707d25: GEL/ALL/MKD/RSD/BYN keep cents",
            Convert.ToString(Decimals("(دینار مقدونیه)")) + "/" +
            Convert.ToString(Decimals("(روبل بلاروس)")));
        Check(Format("مبلغ (لاری گرجستان)") != null &&
              Format("مبلغ (لاری گرجستان)").Contains(".00") &&
              Format("مبلغ (دینار مقدونیه)") != null &&
              Format("مبلغ (دینار مقدونیه)").Contains(".00") &&
              !Format("مبلغ (دینار مقدونیه)").Contains(".000"),
            "db1707d25: GEL/MKD display cents, not fils",
            Format("مبلغ (دینار مقدونیه)"));
    }

    private static void StatusVocabulary()
    {
        // Lost/stolen/damaged/defective/abandoned assets and
        // goods entered money totals while ضایع/اسقاطی/scrapped
        // were excluded.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "سالم", "موجود", "گمشده", "مفقود",
                "سرقت‌شده", "دزدیده‌شده", "آسیب‌دیده", "خراب",
                "معیوب", "متروکه", "غیرقابل استفاده",
                "lost", "stolen", "damaged", "defective",
                "abandoned", "missing"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("گمشده") &&
              excluded.Contains("مفقود") &&
              excluded.Contains("سرقت‌شده") &&
              excluded.Contains("دزدیده‌شده") &&
              excluded.Contains("آسیب‌دیده") &&
              excluded.Contains("خراب") &&
              excluded.Contains("معیوب") &&
              excluded.Contains("متروکه") &&
              excluded.Contains("غیرقابل استفاده") &&
              excluded.Contains("lost") &&
              excluded.Contains("stolen") &&
              excluded.Contains("damaged") &&
              excluded.Contains("defective") &&
              excluded.Contains("abandoned") &&
              excluded.Contains("missing") &&
              !excluded.Contains("فعال") &&
              !excluded.Contains("سالم") &&
              !excluded.Contains("موجود"),
            "db1707d25: Dari lost/stolen/damaged status excluded",
            string.Join(",", excluded));
    }
}
