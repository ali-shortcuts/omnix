using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1407d25 (2026-12-25 14:07 Kabul, database/Word/PPT lane):
// backlog — bare دینار (ambiguous: KWD/BHD/JOD/IQD/TND/LYD/DZD…)
// named no currency, so افغانی/دینار under نوع پرداخت summed in
// one total and fils rounded to whole units; header preview
// promised Journal Reject while capture made the entry
// evidence-only when SectionFingerprint was unreadable (preview
// never checked it, and read PageSetup/LinkToPrevious unguarded).
// Fresh: qualified-currency collapses (ریال یمن->IRR, پوند
// لبنان->GBP, دالر تایوان->USD, روپیه سریلانکا->PKR), regional
// currencies unrecognised (فرانک/لیره/ین/وون/روبل/تنگه/سومونی/
// منات/سوم), Dari returned/written-off status vocabulary
// (مرجوعی/عودت/ابطال/ملغی). COM wiring is a source contract.
internal static class BughuntDb1407d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string Src(string path)
    {
        foreach (string prefix in new[]
                 { "", "../../", "../../../", "../../../../" })
            if (File.Exists(prefix + path))
                return File.ReadAllText(prefix + path);
        return "";
    }

    private static string Slice(string src, string start, string end)
    {
        int a = src.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return "";
        int b = src.IndexOf(end, a + start.Length,
            StringComparison.Ordinal);
        return b < 0 ? src.Substring(a) : src.Substring(a, b - a);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        BareDinar();
        HeaderPreviewParity();
        QualifiedCollapses();
        RegionalCurrencies();
        StatusVocabulary();
    }

    private static DbEntity ChoiceEntity(string label,
        params string[] choices)
    {
        return new DbEntity
        {
            Key = "sales",
            Fields = new List<DbField>
            {
                new DbField
                {
                    Key = "pay_currency", Label = label,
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

    private static DbEntity MoneyEntity(string rateLabel,
        string totalLabel, string formula)
    {
        return new DbEntity
        {
            Key = "ex",
            Fields = new List<DbField>
            {
                new DbField
                { Key = "qty", Label = "تعداد", Type = "number" },
                new DbField
                { Key = "rate", Label = rateLabel, Type = "money" },
                new DbField
                {
                    Key = "total", Label = totalLabel,
                    Type = "formula", Formula = formula
                }
            }
        };
    }

    private static void BareDinar()
    {
        // Bare دینار names no country: it must not guess KWD, but
        // it is a currency of its own — distinct from افغانی and
        // from every qualified dinar, keeping 3 decimals so fils
        // of the common dinars survive (rounding to 3 never loses
        // a 2-decimal dinar either).
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دینار)")
                .SequenceEqual(new[] { "DINAR" }),
            "db1407d25: bare دینار is its own ambiguous currency",
            string.Join(",", AccountingSemantics
                .CurrenciesNamedInLabel("مبلغ (دینار)")));
        Check(AccountingSemantics.CurrenciesNamedInLabel("Amount (dinar)")
                .SequenceEqual(new[] { "DINAR" }),
            "db1407d25: bare dinar (en) is DINAR");
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                "مبلغ (دینار کویت)")
                .SequenceEqual(new[] { "KWD" }),
            "db1407d25: qualified دینار کویت stays KWD only");
        Check(AccountingSemantics.CurrencyField(
                ChoiceEntity("نوع پرداخت", "افغانی", "دینار")) != null,
            "db1407d25: AFN/bare-دینار choice splits totals");
        Check(AccountingSemantics.CurrencyField(
                ChoiceEntity("نوع پرداخت", "دینار", "دینار کویت"))
                != null,
            "db1407d25: bare vs qualified dinar split totals");
        Check(AccountingSemantics.CanonicalDimensionChoice("دینار") != null &&
              AccountingSemantics.CanonicalDimensionChoice("دینار") ==
              AccountingSemantics.CanonicalDimensionChoice("dinar") &&
              AccountingSemantics.CanonicalDimensionChoice("دینار") !=
              AccountingSemantics.CanonicalDimensionChoice("دینار کویت"),
            "db1407d25: دینار/dinar synonyms, not KWD synonym");
        var dinar = MoneyEntity("نرخ (دینار)", "مجموع (دینار)",
            "{qty}*{rate}");
        Check(AccountingSemantics.MoneyDecimals(
                dinar, dinar.Field("total")) == 3,
            "db1407d25: bare دینار total keeps 3 decimals",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                dinar, dinar.Field("total"))));
        var spec = new DatabaseSpec { Language = "fa" };
        string format = DesignSystem.NumberFormatFor(spec, new DbField
        {
            Key = "amount_dinar", Label = "مبلغ (دینار)", Type = "money"
        });
        Check(format != null && format.Contains(".000"),
            "db1407d25: bare دینار display has 3 decimals", format);
        string split = DesignSystem.MoneyFormatForCurrency(spec, "دینار");
        Check(split != null && split.Contains(".000"),
            "db1407d25: bare دینار split format 3 decimals", split);
    }

    private static void HeaderPreviewParity()
    {
        // Capture (WordHostAdapter) makes the snapshot
        // evidence-only when SectionFingerprint(section) is null;
        // preview (OfficeCapabilityEngine.ReviewPreview) never
        // checked the fingerprint and read PageSetup/
        // LinkToPrevious unguarded, so it promised "Journal
        // Reject can restore" for an entry Reject would refuse,
        // or threw out of preview instead of saying so.
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string preview = Slice(engine,
            "private static WritePreview ReviewPreview",
            "if (id == \"text.find_replace\")");
        Check(preview.Contains("SectionFingerprint"),
            "db1407d25: header preview checks section fingerprint");
        string adapter = Src(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(adapter.Contains("WordReviewCom.SectionFingerprint") &&
              engine.Contains(
                  "public static string SectionFingerprint"),
            "db1407d25: one shared SectionFingerprint for preview+capture");
        // Preview identity reads fail closed into the blocker,
        // never throw past the approval preview.
        Check(preview.Contains("catch") &&
              preview.Contains("could not be read"),
            "db1407d25: header preview identity read fails closed");
    }

    private static void QualifiedCollapses()
    {
        // Same collapse family as ریال سعودی/دالر کانادایی:
        // qualified variants read as the generic currency.
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (ریال یمن)")
                .SequenceEqual(new[] { "YER" }),
            "db1407d25: Yemeni rial is YER, not IRR",
            string.Join(",", AccountingSemantics
                .CurrenciesNamedInLabel("مبلغ (ریال یمن)")));
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (پوند لبنان)")
                .SequenceEqual(new[] { "LBP" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (پوند سوریه)")
                .SequenceEqual(new[] { "SYP" }),
            "db1407d25: Lebanese/Syrian pound not GBP");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دالر تایوان)")
                .SequenceEqual(new[] { "TWD" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دالر جامائیکا)")
                .SequenceEqual(new[] { "JMD" }),
            "db1407d25: Taiwan/Jamaica dollar not USD");
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                "مبلغ (روپیه سریلانکا)")
                .SequenceEqual(new[] { "LKR" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (روپیه نپال)")
                .SequenceEqual(new[] { "NPR" }),
            "db1407d25: Sri Lanka/Nepal rupee not PKR");
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                "مبلغ (دینار الجزایر)")
                .SequenceEqual(new[] { "DZD" }),
            "db1407d25: Algerian dinar is DZD, not bare DINAR");
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "نوع پرداخت", "ریال", "ریال یمن")) != null,
            "db1407d25: IRR/YER choice splits totals");
        // Cents survive on a qualified-cents total.
        var twd = MoneyEntity("نرخ (دالر تایوان)",
            "مجموع (دالر تایوان)", "{qty}*{rate}");
        Check(AccountingSemantics.MoneyDecimals(
                twd, twd.Field("total")) == 2,
            "db1407d25: TWD total keeps cents",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                twd, twd.Field("total"))));
    }

    private static void RegionalCurrencies()
    {
        // Trade-region currencies named no currency at all, so
        // افغانی/فرانک under نوع پرداخت summed in one total.
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (فرانک)")
                .SequenceEqual(new[] { "CHF" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (لیره)")
                .SequenceEqual(new[] { "TRY" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (روبل)")
                .SequenceEqual(new[] { "RUB" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (تنگه)")
                .SequenceEqual(new[] { "KZT" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (سومونی)")
                .SequenceEqual(new[] { "TJS" }),
            "db1407d25: franc/lira/rouble/tenge/somoni recognised");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (ین ژاپن)")
                .SequenceEqual(new[] { "JPY" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (وون کره)")
                .SequenceEqual(new[] { "KRW" }),
            "db1407d25: yen/won recognised");
        // منات/سوم are ambiguous like دینار (AZN/TMT, UZS/KGS):
        // own code bare, qualified names the country.
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (منات)")
                .SequenceEqual(new[] { "MANAT" }) &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (منات آذربایجان)")
                .SequenceEqual(new[] { "AZN" }) &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (منات ترکمنستان)")
                .SequenceEqual(new[] { "TMT" }),
            "db1407d25: bare/qualified manat");
        Check(AccountingSemantics.CurrenciesNamedInLabel(
                "مبلغ (سوم ازبکستان)")
                .SequenceEqual(new[] { "UZS" }) &&
              AccountingSemantics.CurrenciesNamedInLabel(
                  "مبلغ (سوم قرقیزستان)")
                .SequenceEqual(new[] { "KGS" }),
            "db1407d25: qualified som UZS/KGS");
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "نوع پرداخت", "افغانی", "فرانک")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                  "نوع پرداخت", "افغانی", "تنگه")) != null,
            "db1407d25: AFN/franc and AFN/tenge split totals");
        Check(AccountingSemantics.IsCurrencyChoice("فرانک") &&
              AccountingSemantics.IsCurrencyChoice("لیره ترکیه") &&
              AccountingSemantics.IsCurrencyChoice("منات"),
            "db1407d25: regional choices are currency choices");
        // درآمد (income) must never read as درام (AMD): آ folds
        // to ا, so a bare-درام word match would poison every
        // income heading. سومین (third) likewise not سوم.
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ درآمد")
                .Length == 0 &&
              AccountingSemantics.CurrenciesNamedInLabel("قسط سومین")
                .Length == 0,
            "db1407d25: درآمد/سومین name no currency");
        // JPY/KRW are whole-unit (ISO minor unit 0): cents
        // rounding would invent sen/won fractions in display.
        var jpy = MoneyEntity("نرخ (ین ژاپن)", "مجموع (ین ژاپن)",
            "{qty}*{rate}");
        Check(AccountingSemantics.MoneyDecimals(
                jpy, jpy.Field("total")) == 0,
            "db1407d25: JPY total whole units",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                jpy, jpy.Field("total"))));
        var chf = MoneyEntity("نرخ (فرانک)", "مجموع (فرانک)",
            "{qty}*{rate}");
        Check(AccountingSemantics.MoneyDecimals(
                chf, chf.Field("total")) == 2,
            "db1407d25: CHF total keeps rappen",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                chf, chf.Field("total"))));
    }

    private static void StatusVocabulary()
    {
        // Returned-goods / annulled / written-off Dari spellings
        // entered money totals while برگشتی/باطل were excluded.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "تکمیل‌شده", "مرجوعی", "مرجوع", "مرجوع‌شده",
                "عودت‌شده", "عودتی", "ابطال‌شده", "ملغی",
                "غیرقابل وصول", "سوخت‌شده"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("مرجوعی") &&
              excluded.Contains("مرجوع") &&
              excluded.Contains("مرجوع‌شده") &&
              excluded.Contains("عودت‌شده") &&
              excluded.Contains("عودتی") &&
              excluded.Contains("ابطال‌شده") &&
              excluded.Contains("ملغی") &&
              excluded.Contains("غیرقابل وصول") &&
              excluded.Contains("سوخت‌شده") &&
              !excluded.Contains("تکمیل‌شده"),
            "db1407d25: Dari returned/annulled/written-off excluded",
            string.Join(",", excluded));
    }
}
