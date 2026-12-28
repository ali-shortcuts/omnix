using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db1907d25 (2026-12-25 19:07 Kabul, database/Word/PPT lane):
// backlog — SDG/SSP collapsed into GBP (سودان hides inside
// سودان جنوبی, Sudanese inside South Sudanese); LSL/SZL/ERN/
// CVE named no currency; BRL: رئال folds to ریال so رئال
// برزیل read as Iranian rial, English bare "real" is a word;
// dollar qualifiers XCD/FJD/TTD/BBD/BSD/BZD/BND/KYD collapsed
// into USD, and CAD/AUD/NZD/HKD/SGD/EGP/SAR/QAR/MAD/INR had
// no canonical choice (دالر کانادا vs CAD split totals).
// Fresh status: archived/trashed/superseded/deprecated/
// deactivated/discontinued + بایگانی/جایگزین‌شده entered
// totals. Word/PPT: case-variant duplicate keys
// ({"title":..,"Title":..}) silently dropped one value.
// COM unprovable here.
internal static class BughuntDb1907d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        BacklogCurrencies();
        DollarQualifiers();
        StatusVocabulary();
        DuplicateKeys();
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

    private static void BacklogCurrencies()
    {
        Check(SameCodes("مبلغ (پوند سودان)", "SDG") &&
              SameCodes("مبلغ (پوند سودانی)", "SDG") &&
              SameCodes("Amount (Sudanese pound)", "SDG") &&
              SameCodes("مبلغ (SDG)", "SDG") &&
              SameCodes("مبلغ (پوند)", "GBP"),
            "db1907d25: Sudanese pound SDG, bare GBP",
            Codes("مبلغ (پوند سودان)"));
        // South trap: سودان جنوبی is SSP only, never SDG+SSP;
        // mixed headings keep both, and a bare پوند beside
        // SSP stays GBP.
        Check(SameCodes("مبلغ (پوند سودان جنوبی)", "SSP") &&
              SameCodes("Amount (South Sudanese pound)", "SSP") &&
              SameCodes("مبلغ (SSP)", "SSP") &&
              SameCodes("مبلغ (پوند سودان و پوند سودان جنوبی)",
                  "SDG", "SSP") &&
              SameCodes("Amount (Sudanese pound and " +
                  "South Sudanese pound)", "SDG", "SSP") &&
              SameCodes("مبلغ (پوند سودان جنوبی و پوند)",
                  "SSP", "GBP"),
            "db1907d25: South Sudanese SSP, mixed kept",
            Codes("مبلغ (پوند سودان و پوند سودان جنوبی)"));
        Check(SameCodes("مبلغ (لوتی لسوتو)", "LSL") &&
              SameCodes("Amount (Lesotho loti)", "LSL") &&
              SameCodes("Amount (maloti)", "LSL") &&
              SameCodes("مبلغ (LSL)", "LSL"),
            "db1907d25: Lesotho loti LSL",
            Codes("مبلغ (لوتی لسوتو)"));
        Check(SameCodes("مبلغ (لیلانگنی اسواتینی)", "SZL") &&
              SameCodes("مبلغ (لیلانگنی)", "SZL") &&
              SameCodes("Amount (Swazi lilangeni)", "SZL") &&
              SameCodes("Amount (emalangeni)", "SZL") &&
              SameCodes("مبلغ (SZL)", "SZL"),
            "db1907d25: Swazi lilangeni SZL",
            Codes("مبلغ (لیلانگنی)"));
        Check(SameCodes("مبلغ (ناکفا اریتره)", "ERN") &&
              SameCodes("مبلغ (ناکفا)", "ERN") &&
              SameCodes("Amount (Eritrean nakfa)", "ERN") &&
              SameCodes("مبلغ (ERN)", "ERN"),
            "db1907d25: Eritrean nakfa ERN",
            Codes("مبلغ (ناکفا)"));
        Check(SameCodes("مبلغ (اسکودو کیپ ورد)", "CVE") &&
              SameCodes("مبلغ (اسکودو)", "CVE") &&
              SameCodes("Amount (Cape Verdean escudo)", "CVE") &&
              SameCodes("مبلغ (CVE)", "CVE"),
            "db1907d25: Cape Verdean escudo CVE",
            Codes("مبلغ (اسکودو)"));
        // رئال folds to ریال: qualified is BRL, bare stays
        // IRR, mixed keeps both; English bare "real" is the
        // adjective, never a currency.
        Check(SameCodes("مبلغ (رئال برزیل)", "BRL") &&
              SameCodes("Amount (Brazilian real)", "BRL") &&
              SameCodes("مبلغ (BRL)", "BRL") &&
              SameCodes("مبلغ (ریال)", "IRR") &&
              SameCodes("مبلغ (رئال برزیل و ریال)", "BRL", "IRR") &&
              SameCodes("real amount"),
            "db1907d25: Brazilian real BRL, bare ریال IRR",
            Codes("مبلغ (رئال برزیل و ریال)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "پوند سودان جنوبی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "پوند سودان", "پوند سودان جنوبی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "رئال برزیل")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "ناکفا")) != null,
            "db1907d25: SDG/SSP/BRL/ERN choice splits");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "پوند سودان") == "cur:SDG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "sdg") == "cur:SDG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پوند سودان جنوبی") == "cur:SSP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ssp") == "cur:SSP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لوتی لسوتو") == "cur:LSL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "maloti") == "cur:LSL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لیلانگنی") == "cur:SZL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "emalangeni") == "cur:SZL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ناکفا") == "cur:ERN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "nakfa") == "cur:ERN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "اسکودو") == "cur:CVE" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "escudo") == "cur:CVE" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "رئال برزیل") == "cur:BRL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "brl") == "cur:BRL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "real") == null,
            "db1907d25: backlog canonical labels, real null");
        Check(Decimals("(پوند سودان)") == 2 &&
              Decimals("(پوند سودان جنوبی)") == 2 &&
              Decimals("(لوتی لسوتو)") == 2 &&
              Decimals("(لیلانگنی)") == 2 &&
              Decimals("(ناکفا)") == 2 &&
              Decimals("(اسکودو)") == 2 &&
              Decimals("(رئال برزیل)") == 2,
            "db1907d25: SDG/SSP/LSL/SZL/ERN/CVE/BRL cents",
            Convert.ToString(Decimals("(رئال برزیل)")));
    }

    private static void DollarQualifiers()
    {
        Check(SameCodes("مبلغ (دالر کارائیب شرقی)", "XCD") &&
              SameCodes("Amount (East Caribbean dollar)", "XCD") &&
              SameCodes("مبلغ (XCD)", "XCD") &&
              SameCodes("مبلغ (دالر فیجی)", "FJD") &&
              SameCodes("Amount (Fijian dollar)", "FJD") &&
              SameCodes("مبلغ (دالر ترینیداد)", "TTD") &&
              SameCodes("Amount (Trinidad dollar)", "TTD") &&
              SameCodes("مبلغ (دالر باربادوس)", "BBD") &&
              SameCodes("Amount (Barbadian dollar)", "BBD"),
            "db1907d25: XCD/FJD/TTD/BBD dollars",
            Codes("مبلغ (دالر فیجی)"));
        Check(SameCodes("مبلغ (دالر باهاما)", "BSD") &&
              SameCodes("Amount (Bahamian dollar)", "BSD") &&
              SameCodes("مبلغ (دالر بلیز)", "BZD") &&
              SameCodes("Amount (Belize dollar)", "BZD") &&
              SameCodes("مبلغ (دالر برونئی)", "BND") &&
              SameCodes("Amount (Brunei dollar)", "BND") &&
              SameCodes("مبلغ (دالر جزایر کیمن)", "KYD") &&
              SameCodes("Amount (Cayman dollar)", "KYD") &&
              SameCodes("مبلغ (دالر فیجی و دالر)", "FJD", "USD") &&
              SameCodes("مبلغ (دالر)", "USD"),
            "db1907d25: BSD/BZD/BND/KYD dollars, mixed USD",
            Codes("مبلغ (دالر فیجی و دالر)"));
        // Qualified choices had no canonical form: دالر کانادا
        // and CAD split one currency's totals per spelling.
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "دالر کانادا") == "cur:CAD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر کانادایی") == "cur:CAD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "cad") == "cur:CAD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر استرالیا") == "cur:AUD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "aud") == "cur:AUD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر نیوزیلند") == "cur:NZD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "nzd") == "cur:NZD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر هنگ‌کنگ") == "cur:HKD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "hkd") == "cur:HKD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر سنگاپور") == "cur:SGD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "sgd") == "cur:SGD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر فیجی") == "cur:FJD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "xcd") == "cur:XCD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "kyd") == "cur:KYD",
            "db1907d25: dollar-qualified canonical labels");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "پوند مصر") == "cur:EGP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "egp") == "cur:EGP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ریال سعودی") == "cur:SAR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "sar") == "cur:SAR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "ریال قطر") == "cur:QAR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "qar") == "cur:QAR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "درهم مراکش") == "cur:MAD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mad") == "cur:MAD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "روپیه هند") == "cur:INR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "inr") == "cur:INR" &&
              AccountingSemantics.IsCurrencyChoice("cad") &&
              AccountingSemantics.IsCurrencyChoice("xcd") &&
              AccountingSemantics.IsCurrencyChoice("brl"),
            "db1907d25: EGP/SAR/QAR/MAD/INR canonical labels");
        Check(Decimals("(دالر فیجی)") == 2 &&
              Decimals("(دالر کارائیب شرقی)") == 2 &&
              Decimals("(دالر جزایر کیمن)") == 2,
            "db1907d25: FJD/XCD/KYD keep cents",
            Convert.ToString(Decimals("(دالر فیجی)")));
    }

    private static void StatusVocabulary()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "بایگانی", "بایگانی‌شده", "جایگزین‌شده",
                "جایگزین شده", "archived", "trashed",
                "superseded", "deprecated", "deactivated",
                "discontinued"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db1907d25: archived/superseded/deprecated excluded",
            string.Join(",", excluded));
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void DuplicateKeys()
    {
        // Case-variant duplicates passed the known-key check
        // and one value was silently dropped.
        Check(Throws(() => DocumentCompiler.CompileDeck(
                JArray.Parse("[{\"title\":\"a\",\"Title\":\"b\"}]"),
                1)),
            "db1907d25: deck duplicate title key refused");
        Check(Throws(() => DocumentCompiler.CompileWordSections(
                "t", JArray.Parse(
                    "[{\"heading\":\"h\",\"Heading\":\"x\"," +
                    "\"body\":\"b\"}]"), false)),
            "db1907d25: Word duplicate heading key refused");
        Check(Throws(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse(
                    "[{\"text\":\"a\",\"role\":\"body\"," +
                    "\"Role\":\"title\"}]"), false)),
            "db1907d25: Word duplicate role key refused");
        // Single keys in any case still compile.
        var steps = DocumentCompiler.CompileDeck(
            JArray.Parse("[{\"Title\":\"a\",\"Body\":\"b\"}]"), 1);
        Check(steps.Count == 1,
            "db1907d25: single Title/Body keys still compile");
    }
}
