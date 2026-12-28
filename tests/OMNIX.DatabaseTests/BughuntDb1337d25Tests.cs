using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// db1337d25 (2026-12-25 13:37 Kabul, database/Word/PPT lane):
// backlog — 3-decimal currencies OMR/KWD/BHD/JOD unrecognized
// (ریال عمان collapsed to IRR, دینار کویت named no currency, fils
// rounded away at 2 decimals), pre-fix mixed-format header journal
// entries undetectable on revert — plus fresh Dari status
// vocabulary (غیرفعال/ناموفق/معلق/مسدود) and RoundMoney destroying
// >15-digit AFN integers. COM-bound wiring is a source contract,
// as in previous shards; pure helpers are tested behaviourally.
internal static class BughuntDb1337d25Tests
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

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        ThreeDecimalCurrencies();
        LegacyHeaderJournal();
        StatusVocabulary();
        RoundMoneyLarge();
    }

    private static DbEntity MoneyEntity(string rateLabel,
        string totalLabel, string formula)
    {
        var entity = new DbEntity { Key = "ex" };
        entity.Fields = new List<DbField>
        {
            new DbField { Key = "qty", Label = "تعداد", Type = "number" },
            new DbField { Key = "rate", Label = rateLabel, Type = "money" },
            new DbField
            {
                Key = "total", Label = totalLabel,
                Type = "formula", Formula = formula
            }
        };
        return entity;
    }

    private static void ThreeDecimalCurrencies()
    {
        // Qualified 3-decimal currencies (ISO minor unit = 3):
        // ریال عمان read as IRR, دینار کویت/بحرین/اردن named no
        // currency at all, so totals summed them with other money
        // and stored rounding cut fils to cents/whole units.
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (ریال عمان)")
                .SequenceEqual(new[] { "OMR" }),
            "db1337d25: Omani rial is OMR, not IRR");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دینار کویت)")
                .SequenceEqual(new[] { "KWD" }),
            "db1337d25: Kuwaiti dinar is KWD");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دینار بحرین)")
                .SequenceEqual(new[] { "BHD" }),
            "db1337d25: Bahraini dinar is BHD");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دینار اردن)")
                .SequenceEqual(new[] { "JOD" }),
            "db1337d25: Jordanian dinar is JOD");
        // Same ISO 3-decimal dinar family.
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دینار عراق)")
                .SequenceEqual(new[] { "IQD" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دینار تونس)")
                .SequenceEqual(new[] { "TND" }) &&
              AccountingSemantics.CurrenciesNamedInLabel("مبلغ (دینار لیبیا)")
                .SequenceEqual(new[] { "LYD" }),
            "db1337d25: Iraqi/Tunisian/Libyan dinars recognised");
        Check(AccountingSemantics.CurrenciesNamedInLabel("Amount (OMR)")
                .Contains("OMR") &&
              AccountingSemantics.CurrenciesNamedInLabel("Amount (KWD)")
                .Contains("KWD") &&
              AccountingSemantics.CurrenciesNamedInLabel("Amount (BHD)")
                .Contains("BHD") &&
              AccountingSemantics.CurrenciesNamedInLabel("Amount (JOD)")
                .Contains("JOD"),
            "db1337d25: explicit OMR/KWD/BHD/JOD codes recognised");
        Check(AccountingSemantics.CurrenciesNamedInLabel("مبلغ (ریال)")
                .SequenceEqual(new[] { "IRR" }),
            "db1337d25: generic ریال stays IRR");
        Check(AccountingSemantics.IsCurrencyChoice("دینار کویت") &&
              AccountingSemantics.IsCurrencyChoice("KWD") &&
              AccountingSemantics.IsCurrencyChoice("ریال عمان"),
            "db1337d25: 3-decimal choices are currency choices");
        // Choice dimension whatever the label wording: افغانی +
        // دینار کویت under نوع پرداخت summed in one total.
        var mixed = new DbEntity { Key = "sales" };
        mixed.Fields = new List<DbField>
        {
            new DbField
            {
                Key = "pay_currency", Label = "نوع پرداخت",
                Type = "choice",
                Choices = new List<string> { "افغانی", "دینار کویت" }
            },
            new DbField { Key = "amount", Label = "مبلغ", Type = "money" }
        };
        Check(AccountingSemantics.CurrencyField(mixed) != null,
            "db1337d25: AFN/KWD choice splits totals");
        // Stored rounding keeps 3 decimals, not cents/whole.
        var kwd = MoneyEntity("نرخ (دینار کویت)", "مجموع (دینار کویت)",
            "{qty}*{rate}");
        Check(AccountingSemantics.MoneyDecimals(kwd, kwd.Field("total")) == 3,
            "db1337d25: KWD total keeps fils (3 decimals)",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                kwd, kwd.Field("total"))));
        // Cross-currency conversion into OMR by division.
        var omr = MoneyEntity("مبلغ (افغانی)", "مجموع (ریال عمان)",
            "{rate}/{qty}");
        Check(AccountingSemantics.MoneyDecimals(omr, omr.Field("total")) == 3,
            "db1337d25: AFN->OMR conversion keeps 3 decimals",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                omr, omr.Field("total"))));
        // Mixed AFN/KWD sheet, bare total label: fils survive.
        var sheet = new DbEntity { Key = "sales" };
        sheet.Fields = new List<DbField>
        {
            new DbField
            {
                Key = "currency", Label = "واحد پول", Type = "choice",
                Choices = new List<string> { "افغانی", "دینار کویت" }
            },
            new DbField { Key = "qty", Label = "تعداد", Type = "number" },
            new DbField { Key = "rate", Label = "نرخ", Type = "money" },
            new DbField
            {
                Key = "total", Label = "مجموع", Type = "formula",
                Formula = "{qty}*{rate}"
            }
        };
        Check(AccountingSemantics.MoneyDecimals(sheet, sheet.Field("total")) == 3,
            "db1337d25: mixed AFN/KWD total keeps 3 decimals",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                sheet, sheet.Field("total"))));
        // Display format shows the third decimal stored rounding kept.
        var spec = new DatabaseSpec { Language = "fa" };
        string format = DesignSystem.NumberFormatFor(spec, new DbField
        {
            Key = "amount_kwd", Label = "مبلغ (دینار کویت)", Type = "money"
        });
        Check(format != null && format.Contains(".000"),
            "db1337d25: KWD display format has 3 decimals", format);
        string split = DesignSystem.MoneyFormatForCurrency(
            spec, "دینار کویت");
        Check(split != null && split.Contains(".000"),
            "db1337d25: KWD split-total format has 3 decimals", split);
    }

    private static void LegacyHeaderJournal()
    {
        // Pre-fix header entries recorded only plain before/after
        // text: a mixed-format original was flattened at apply and
        // revert (checking the CURRENT uniform range) could not
        // detect it, claiming a faithful restore. Entries without
        // the capture-time format verification are evidence-only,
        // like hashless legacy entries elsewhere in the journal.
        var legacy = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\docs\letter.docx"),
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.WordHeaderFooterText,
                WordSectionIndex = 1, WordStory = "primaryheader",
                BeforeText = "old", AfterText = "new"
            }
        };
        Check(!legacy.Reversible,
            "db1337d25: unverified legacy header entry not reversible");
        legacy.Snapshot.WordHeaderFooterFormatVerified = true;
        Check(legacy.Reversible,
            "db1337d25: verified header entry reversible");
        Check(legacy.Snapshot.ForPartialFailure()
                .WordHeaderFooterFormatVerified &&
              !legacy.Snapshot.ForPartialFailure().Truncated,
            "db1337d25: partial copy keeps format verification");
        string adapter = Src(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(adapter.Contains("WordHeaderFooterFormatVerified"),
            "db1337d25: header capture/revert checks format verification");
    }

    private static void StatusVocabulary()
    {
        // Dari twins of inactive/suspended/failed/blocked entered
        // money totals while their English spellings were excluded.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "موفق", "غیرفعال", "غیر فعال", "ناموفق",
                "پرداخت ناموفق", "معلق", "تعلیق‌شده", "مسدود",
                "failed", "blocked"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("غیرفعال") &&
              excluded.Contains("غیر فعال") &&
              excluded.Contains("ناموفق") &&
              excluded.Contains("پرداخت ناموفق") &&
              excluded.Contains("معلق") &&
              excluded.Contains("تعلیق‌شده") &&
              excluded.Contains("مسدود") &&
              excluded.Contains("failed") &&
              excluded.Contains("blocked") &&
              !excluded.Contains("فعال") &&
              !excluded.Contains("موفق"),
            "db1337d25: Dari inactive/failed/suspended excluded",
            string.Join(",", excluded));
    }

    private static void RoundMoneyLarge()
    {
        // G15 snap in RoundMoney rewrote 1000000000000001 AFN as
        // 1E+15: chained {big}+1 verified a correct build 1 short.
        var afn = MoneyEntity("نرخ (افغانی)", "مجموع (افغانی)",
            "{qty}*{rate}");
        Check(AccountingSemantics.RoundMoney(
                afn, afn.Field("total"), 1000000000000001d)
            == 1000000000000001d,
            "db1337d25: RoundMoney keeps >15-digit AFN integer",
            AccountingSemantics.RoundMoney(
                afn, afn.Field("total"), 1000000000000001d).ToString());
        // The snap still fixes the double-reading cent case.
        var usd = MoneyEntity("نرخ (دالر)", "مجموع (دالر)",
            "{qty}*{rate}");
        Check(AccountingSemantics.RoundMoney(
                usd, usd.Field("total"), 1.005) == 1.01,
            "db1337d25: RoundMoney 1.005 USD still 1.01");
    }
}
