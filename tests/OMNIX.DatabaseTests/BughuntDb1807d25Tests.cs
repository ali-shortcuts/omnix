using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db1807d25 (2026-12-25 18:07 Kabul, database/Word/PPT lane):
// backlog — MWK (Malawian kwacha) named no currency: bare
// کواچا/kwacha stays the ambiguous KWACHA, مالاوی-qualified is
// MWK beside زامبیا ZMW, mixed headings keep every part.
// Fresh currency hunt: GHS/NGN/ETB/GMD/BWP named none either
// (bare سدی hides in اسدی, bare بیر in بیرون, bare پولا in
// پولاد — qualifier-only Dari like درام; English names and
// codes unambiguous). Fresh status hunt: draft/duplicate/
// obsolete/sealed/disposed/on-hold/detained/repossessed/
// foreclosed and Dari پیش‌نویس/مسوده/تکراری/منسوخ/پلمپ/امحا/
// اسقاط entered totals; English noun forms (cancellation,
// termination…) and concatenated ـگردیده typings missed the
// prefix+boundary rule (لغونشده must stay NOT excluded).
// PPT: CompileDeck accepted startIndex 9997 with many slides,
// compiling slide indices past the 10000 capability cap.
// COM unprovable here.
internal static class BughuntDb1807d25Tests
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
        DeckSlideCap();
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
        // MWK backlog: مالاوی-qualified kwacha is its own
        // currency, distinct from ZMW and from bare KWACHA.
        Check(SameCodes("مبلغ (کواچا مالاوی)", "MWK") &&
              SameCodes("Amount (Malawian kwacha)", "MWK") &&
              SameCodes("مبلغ (MWK)", "MWK") &&
              SameCodes("مبلغ (کواچا)", "KWACHA") &&
              SameCodes("مبلغ (کواچا زامبیا)", "ZMW"),
            "db1807d25: Malawian kwacha MWK, bare KWACHA",
            Codes("مبلغ (کواچا مالاوی)"));
        Check(SameCodes("مبلغ (کواچا مالاوی و کواچا زامبیا)",
                  "MWK", "ZMW") &&
              SameCodes("مبلغ (کواچا مالاوی و کواچا)",
                  "MWK", "KWACHA") &&
              SameCodes("مبلغ (کواچا مالاوی و کواچا زامبیا و کواچا)",
                  "MWK", "ZMW", "KWACHA"),
            "db1807d25: mixed kwacha headings keep every part",
            Codes("مبلغ (کواچا مالاوی و کواچا زامبیا و کواچا)"));
        Check(SameCodes("مبلغ (سدی غنا)", "GHS") &&
              SameCodes("Amount (Ghana cedi)", "GHS") &&
              SameCodes("Amount (cedi)", "GHS") &&
              SameCodes("مبلغ (GHS)", "GHS"),
            "db1807d25: Ghana cedi GHS",
            Codes("مبلغ (سدی غنا)"));
        Check(SameCodes("مبلغ (نایرا نایجریا)", "NGN") &&
              SameCodes("مبلغ (نایرا)", "NGN") &&
              SameCodes("Amount (Nigerian naira)", "NGN") &&
              SameCodes("مبلغ (NGN)", "NGN"),
            "db1807d25: Nigerian naira NGN",
            Codes("مبلغ (نایرا)"));
        Check(SameCodes("مبلغ (بیر اتیوپیا)", "ETB") &&
              SameCodes("Amount (Ethiopian birr)", "ETB") &&
              SameCodes("Amount (birr)", "ETB") &&
              SameCodes("مبلغ (ETB)", "ETB"),
            "db1807d25: Ethiopian birr ETB",
            Codes("مبلغ (بیر اتیوپیا)"));
        Check(SameCodes("مبلغ (دالاسی گامبیا)", "GMD") &&
              SameCodes("مبلغ (دالاسی)", "GMD") &&
              SameCodes("Amount (Gambian dalasi)", "GMD") &&
              SameCodes("مبلغ (GMD)", "GMD"),
            "db1807d25: Gambian dalasi GMD",
            Codes("مبلغ (دالاسی)"));
        Check(SameCodes("مبلغ (پولا بوتسوانا)", "BWP") &&
              SameCodes("Amount (Botswana pula)", "BWP") &&
              SameCodes("Amount (pula)", "BWP") &&
              SameCodes("مبلغ (BWP)", "BWP"),
            "db1807d25: Botswana pula BWP",
            Codes("مبلغ (پولا بوتسوانا)"));
        // Qualifier traps: اسدی (a name), بیرون (outside) and
        // پولاد (steel) are not currencies, in headings or
        // choices; the qualified forms are.
        Check(SameCodes("نام اسدی") &&
              SameCodes("مبلغ بیرون") &&
              SameCodes("قیمت پولاد") &&
              !AccountingSemantics.IsCurrencyChoice("اسدی") &&
              !AccountingSemantics.IsCurrencyChoice("بیرون") &&
              !AccountingSemantics.IsCurrencyChoice("پولاد") &&
              AccountingSemantics.IsCurrencyChoice("سدی غنا") &&
              AccountingSemantics.IsCurrencyChoice("بیر اتیوپیا") &&
              AccountingSemantics.IsCurrencyChoice("پولا بوتسوانا") &&
              AccountingSemantics.IsCurrencyChoice("نایرا") &&
              AccountingSemantics.IsCurrencyChoice("دالاسی") &&
              AccountingSemantics.IsCurrencyChoice("mwk"),
            "db1807d25: اسدی/بیرون/پولاد are not currencies",
            Codes("قیمت پولاد"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "کواچا مالاوی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "نایرا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "کواچا مالاوی", "کواچا زامبیا")) != null,
            "db1807d25: AFN/MWK, AFN/NGN, MWK/ZMW split");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "کواچا مالاوی") == "cur:MWK" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mwk") == "cur:MWK" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "سدی غنا") == "cur:GHS" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "cedi") == "cur:GHS" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "نایرا") == "cur:NGN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "naira") == "cur:NGN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "بیر اتیوپیا") == "cur:ETB" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "birr") == "cur:ETB" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالاسی") == "cur:GMD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "dalasi") == "cur:GMD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پولا بوتسوانا") == "cur:BWP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "pula") == "cur:BWP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "اسدی") == null &&
              AccountingSemantics.CanonicalDimensionChoice(
                "بیرون") == null &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پولاد") == null,
            "db1807d25: backlog canonical labels, traps null");
        // ISO minor units are 2 for all six.
        Check(Decimals("(کواچا مالاوی)") == 2 &&
              Decimals("(سدی غنا)") == 2 &&
              Decimals("(نایرا)") == 2 &&
              Decimals("(بیر اتیوپیا)") == 2 &&
              Decimals("(دالاسی)") == 2 &&
              Decimals("(پولا بوتسوانا)") == 2,
            "db1807d25: MWK/GHS/NGN/ETB/GMD/BWP keep cents",
            Convert.ToString(Decimals("(کواچا مالاوی)")) + "/" +
            Convert.ToString(Decimals("(نایرا)")));
        Check(Format("مبلغ (کواچا مالاوی)") != null &&
              Format("مبلغ (کواچا مالاوی)").Contains(".00") &&
              Format("مبلغ (نایرا)") != null &&
              Format("مبلغ (نایرا)").Contains(".00"),
            "db1807d25: MWK/NGN display cents",
            Format("مبلغ (کواچا مالاوی)"));
    }

    private static void StatusVocabulary()
    {
        // Draft/duplicate/obsolete/sealed/disposed/on-hold
        // rows entered money totals while لغو/حذف were
        // excluded; Dari twins likewise.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "نهایی", "پیش‌نویس", "پیشنویس", "مسوده",
                "تکراری", "منسوخ", "منسوخ‌شده", "پلمپ", "پلمپ‌شده",
                "امحا", "امحاشده", "اسقاط", "اسقاط‌شده",
                "draft", "duplicate", "duplicated", "obsolete",
                "sealed", "disposed", "on hold", "on-hold",
                "held", "detained", "repossessed", "foreclosed"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("پیش‌نویس") &&
              excluded.Contains("پیشنویس") &&
              excluded.Contains("مسوده") &&
              excluded.Contains("تکراری") &&
              excluded.Contains("منسوخ") &&
              excluded.Contains("منسوخ‌شده") &&
              excluded.Contains("پلمپ") &&
              excluded.Contains("پلمپ‌شده") &&
              excluded.Contains("امحا") &&
              excluded.Contains("امحاشده") &&
              excluded.Contains("اسقاط") &&
              excluded.Contains("اسقاط‌شده") &&
              excluded.Contains("draft") &&
              excluded.Contains("duplicate") &&
              excluded.Contains("duplicated") &&
              excluded.Contains("obsolete") &&
              excluded.Contains("sealed") &&
              excluded.Contains("disposed") &&
              excluded.Contains("on hold") &&
              excluded.Contains("on-hold") &&
              excluded.Contains("held") &&
              excluded.Contains("detained") &&
              excluded.Contains("repossessed") &&
              excluded.Contains("foreclosed") &&
              !excluded.Contains("فعال") &&
              !excluded.Contains("نهایی"),
            "db1807d25: draft/duplicate/obsolete/sealed excluded",
            string.Join(",", excluded));
        // English noun forms of already-excluded verbs:
        // prefix+boundary matching missed every one.
        var nouns = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "active", "cancellation", "termination",
                "resignation", "retirement", "suspension",
                "deletion", "rejection", "refund", "expiry",
                "failure", "withdrawal", "reversal",
                "annulment", "dissolution", "bankruptcy",
                "dismissal", "expulsion", "confiscation",
                "seizure", "quarantine", "recall", "destruction",
                "abandonment", "damage", "defect", "theft"
            }
        };
        var nounExcluded =
            AccountingSemantics.ExcludedValuesFor(nouns);
        Check(nouns.Choices.Skip(1)
                  .All(c => nounExcluded.Contains(c)) &&
              !nounExcluded.Contains("active"),
            "db1807d25: English noun-form statuses excluded",
            string.Join(",", nounExcluded));
        // Concatenated ـگردیده/ـگردید typings of excluded
        // stems; لغونشده (NOT cancelled) must stay counted,
        // while تأییدنشده stays excluded via its own entry.
        var typed = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "لغوگردیده", "مسدودگردید", "حذفگردیده",
                "ردگردیده", "توقیفگردیده", "لغونشده",
                "تأییدنشده"
            }
        };
        var typedExcluded =
            AccountingSemantics.ExcludedValuesFor(typed);
        Check(typedExcluded.Contains("لغوگردیده") &&
              typedExcluded.Contains("مسدودگردید") &&
              typedExcluded.Contains("حذفگردیده") &&
              typedExcluded.Contains("ردگردیده") &&
              typedExcluded.Contains("توقیفگردیده") &&
              typedExcluded.Contains("تأییدنشده") &&
              !typedExcluded.Contains("لغونشده") &&
              !typedExcluded.Contains("فعال"),
            "db1807d25: concatenated گردیده typings, نشده kept",
            string.Join(",", typedExcluded));
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void DeckSlideCap()
    {
        // startIndex 9997 + 5 slides compiles indices to
        // 10001, past the 10000 slide capability cap: the
        // compiled plan could never execute its last slide.
        var five = JArray.Parse(
            "[{\"title\":\"a\"},{\"title\":\"b\"}," +
            "{\"title\":\"c\"},{\"title\":\"d\"}," +
            "{\"title\":\"e\"}]");
        Check(Throws(() => DocumentCompiler.CompileDeck(five, 9997)),
            "db1807d25: deck past slide 10000 refused");
        var four = JArray.Parse(
            "[{\"title\":\"a\"},{\"title\":\"b\"}," +
            "{\"title\":\"c\"},{\"title\":\"d\"}]");
        var steps = DocumentCompiler.CompileDeck(four, 9997);
        Check(steps.Count == 4 &&
              (string)steps[3]["args"]["index"] == "10000",
            "db1807d25: deck ending at slide 10000 compiles",
            steps.ToString());
    }
}
