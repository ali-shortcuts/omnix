using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1607d25 (2026-12-25 16:07 Kabul, database/Word/PPT lane):
// 15:07 backlog — shilling family KES/UGX/TZS/SOS named no
// currency at all. Fresh hunt: leu family RON/MDL likewise,
// Dari frozen/dormant/halted/shut-down status vocabulary.
// COM itself is unprovable on Linux.
internal static class BughuntDb1607d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        ShillingFamily();
        LeuFamily();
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

    private static void ShillingFamily()
    {
        Check(SameCodes("مبلغ (شیلینگ کنیا)", "KES") &&
              SameCodes("مبلغ (شیلینگ اوگاندا)", "UGX") &&
              SameCodes("مبلغ (شیلینگ تانزانیا)", "TZS") &&
              SameCodes("مبلغ (شیلینگ سومالیا)", "SOS"),
            "db1607d25: Kenyan/Ugandan/Tanzanian/Somali shilling",
            Codes("مبلغ (شیلینگ کنیا)"));
        Check(SameCodes("Amount (Kenyan shilling)", "KES") &&
              SameCodes("مبلغ (UGX)", "UGX") &&
              SameCodes("Amount (Somali shilling)", "SOS"),
            "db1607d25: shilling en/code forms",
            Codes("Amount (Kenyan shilling)"));
        Check(SameCodes("مبلغ (شیلینگ)", "SHILLING"),
            "db1607d25: bare شیلینگ is ambiguous SHILLING",
            Codes("مبلغ (شیلینگ)"));
        Check(SameCodes("مبلغ (شیلینگ کنیا و شیلینگ)",
                  "KES", "SHILLING") &&
              SameCodes("مبلغ (شیلینگ کنیا و شیلینگ اوگاندا)",
                  "KES", "UGX"),
            "db1607d25: mixed shilling headings keep parts",
            Codes("مبلغ (شیلینگ کنیا و شیلینگ)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "شیلینگ کنیا")) != null &&
              AccountingSemantics.IsCurrencyChoice("شیلینگ"),
            "db1607d25: AFN/KES splits, شیلینگ is currency choice");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "شیلینگ اوگاندا") == "cur:UGX" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "شیلینگ") == "cur:SHILLING" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "شیلینگ کنیا") !=
              AccountingSemantics.CanonicalDimensionChoice("شیلینگ"),
            "db1607d25: UGX/SHILLING canonical labels");
        // ISO minor units: UGX 0, KES/TZS/SOS 2.
        Check(Decimals("(شیلینگ اوگاندا)") == 0 &&
              Decimals("(شیلینگ کنیا)") == 2 &&
              Decimals("(شیلینگ سومالیا)") == 2,
            "db1607d25: UGX whole units, KES/SOS cents",
            Convert.ToString(Decimals("(شیلینگ اوگاندا)")) + "/" +
            Convert.ToString(Decimals("(شیلینگ کنیا)")));
        Check(Format("مبلغ (شیلینگ اوگاندا)") != null &&
              !Format("مبلغ (شیلینگ اوگاندا)").Contains(".00") &&
              Format("مبلغ (شیلینگ کنیا)") != null &&
              Format("مبلغ (شیلینگ کنیا)").Contains(".00"),
            "db1607d25: UGX display whole, KES keeps decimals",
            Format("مبلغ (شیلینگ اوگاندا)"));
    }

    private static void LeuFamily()
    {
        Check(SameCodes("مبلغ (لئو رومانیا)", "RON") &&
              SameCodes("مبلغ (لئو مولداوی)", "MDL"),
            "db1607d25: Romanian/Moldovan leu",
            Codes("مبلغ (لئو رومانیا)"));
        Check(SameCodes("Amount (Romanian leu)", "RON") &&
              SameCodes("مبلغ (MDL)", "MDL"),
            "db1607d25: leu en/code forms",
            Codes("Amount (Romanian leu)"));
        Check(SameCodes("مبلغ (لئو)", "LEU"),
            "db1607d25: bare لئو is ambiguous LEU",
            Codes("مبلغ (لئو)"));
        Check(SameCodes("مبلغ (لئو رومانیا و لئو)", "RON", "LEU") &&
              SameCodes("مبلغ (لئو رومانیا و لئو مولداوی)",
                  "RON", "MDL"),
            "db1607d25: mixed leu headings keep parts",
            Codes("مبلغ (لئو رومانیا و لئو)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "لئو رومانیا")) != null &&
              AccountingSemantics.IsCurrencyChoice("لئو"),
            "db1607d25: AFN/RON splits, لئو is currency choice");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "لئو مولداوی") == "cur:MDL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لئو") == "cur:LEU",
            "db1607d25: MDL/LEU canonical labels");
        Check(Decimals("(لئو رومانیا)") == 2 &&
              Decimals("(لئو)") == 2,
            "db1607d25: RON/LEU keep bani decimals",
            Convert.ToString(Decimals("(لئو رومانیا)")));
    }

    private static void StatusVocabulary()
    {
        // Frozen/dormant accounts, halted projects, shut-down
        // branches entered money totals while مسدود/معلق were
        // excluded.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "جاری", "منجمد", "راکد",
                "متوقف‌شده", "تعطیل‌شده",
                "frozen", "dormant", "halted"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("منجمد") &&
              excluded.Contains("راکد") &&
              excluded.Contains("متوقف‌شده") &&
              excluded.Contains("تعطیل‌شده") &&
              excluded.Contains("frozen") &&
              excluded.Contains("dormant") &&
              excluded.Contains("halted") &&
              !excluded.Contains("فعال") &&
              !excluded.Contains("جاری"),
            "db1607d25: Dari frozen/dormant/halted status excluded",
            string.Join(",", excluded));
    }
}
