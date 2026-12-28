using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db1937d25 (2026-12-25 19:37 Kabul, database/Word/PPT lane):
// backlog — dollar qualifiers GYD/LRD/NAD/SBD/SRD collapsed
// into USD, ZWG (Zimbabwe Gold) named none; pound qualifiers
// FKP/GIP/SHP collapsed into GBP; rupee qualifiers MUR/SCR
// collapsed into PKR. Fresh: revoked/blacklisted/defaulted/
// charged-off + محروم/ممنوع statuses entered totals; Word/PPT
// compilers built unbounded steps before the 36-step budget
// check at the very end. COM unprovable here.
internal static class BughuntDb1937d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        DollarBacklog();
        PoundRupeeBacklog();
        CanonicalAndDecimals();
        StatusVocabulary();
        EarlyStepBudget();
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

    private static void DollarBacklog()
    {
        Check(SameCodes("مبلغ (دالر گویانا)", "GYD") &&
              SameCodes("Amount (Guyanese dollar)", "GYD") &&
              SameCodes("مبلغ (GYD)", "GYD") &&
              SameCodes("مبلغ (دالر لیبریا)", "LRD") &&
              SameCodes("Amount (Liberian dollar)", "LRD") &&
              SameCodes("مبلغ (LRD)", "LRD") &&
              SameCodes("مبلغ (دالر نامیبیا)", "NAD") &&
              SameCodes("Amount (Namibian dollar)", "NAD") &&
              SameCodes("مبلغ (NAD)", "NAD"),
            "db1937d25: GYD/LRD/NAD dollars",
            Codes("مبلغ (دالر گویانا)"));
        Check(SameCodes("مبلغ (دالر جزایر سلیمان)", "SBD") &&
              SameCodes("Amount (Solomon Islands dollar)", "SBD") &&
              SameCodes("مبلغ (SBD)", "SBD") &&
              SameCodes("مبلغ (دالر سورینام)", "SRD") &&
              SameCodes("Amount (Surinamese dollar)", "SRD") &&
              SameCodes("مبلغ (SRD)", "SRD") &&
              SameCodes("مبلغ (دالر گویانا و دالر)", "GYD", "USD") &&
              SameCodes("مبلغ (دالر)", "USD"),
            "db1937d25: SBD/SRD dollars, mixed USD",
            Codes("مبلغ (دالر گویانا و دالر)"));
        // ZWG: bare طلا is gold metal and bare "zig" a word;
        // only the qualified forms name the currency.
        Check(SameCodes("مبلغ (زیگ زیمبابوی)", "ZWG") &&
              SameCodes("مبلغ (دالر زیمبابوی)", "ZWG") &&
              SameCodes("Amount (Zimbabwe Gold)", "ZWG") &&
              SameCodes("مبلغ (ZWG)", "ZWG") &&
              SameCodes("مبلغ (طلا)") &&
              SameCodes("zig amount") &&
              SameCodes("مبلغ (دالر زیمبابوی و دالر)", "ZWG", "USD"),
            "db1937d25: Zimbabwe Gold ZWG, bare طلا/zig none",
            Codes("مبلغ (زیگ زیمبابوی)"));
    }

    private static void PoundRupeeBacklog()
    {
        Check(SameCodes("مبلغ (پوند فالکلند)", "FKP") &&
              SameCodes("Amount (Falkland pound)", "FKP") &&
              SameCodes("مبلغ (FKP)", "FKP") &&
              SameCodes("مبلغ (پوند جبل‌الطارق)", "GIP") &&
              SameCodes("Amount (Gibraltar pound)", "GIP") &&
              SameCodes("مبلغ (GIP)", "GIP") &&
              SameCodes("مبلغ (پوند سنت هلنا)", "SHP") &&
              SameCodes("Amount (Saint Helena pound)", "SHP") &&
              SameCodes("مبلغ (SHP)", "SHP") &&
              SameCodes("مبلغ (پوند فالکلند و پوند)", "FKP", "GBP") &&
              SameCodes("مبلغ (پوند)", "GBP"),
            "db1937d25: FKP/GIP/SHP pounds, mixed GBP",
            Codes("مبلغ (پوند جبل‌الطارق)"));
        Check(SameCodes("مبلغ (روپیه موریس)", "MUR") &&
              SameCodes("Amount (Mauritian rupee)", "MUR") &&
              SameCodes("مبلغ (MUR)", "MUR") &&
              SameCodes("مبلغ (روپیه سیشل)", "SCR") &&
              SameCodes("Amount (Seychellois rupee)", "SCR") &&
              SameCodes("مبلغ (SCR)", "SCR") &&
              SameCodes("مبلغ (روپیه موریس و روپیه)", "MUR", "PKR") &&
              SameCodes("مبلغ (روپیه)", "PKR"),
            "db1937d25: MUR/SCR rupees, mixed PKR",
            Codes("مبلغ (روپیه موریس و روپیه)"));
    }

    private static void CanonicalAndDecimals()
    {
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "دالر گویانا") == "cur:GYD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "gyd") == "cur:GYD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر لیبریا") == "cur:LRD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "lrd") == "cur:LRD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر نامیبیا") == "cur:NAD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "nad") == "cur:NAD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر جزایر سلیمان") == "cur:SBD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "sbd") == "cur:SBD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "دالر سورینام") == "cur:SRD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "srd") == "cur:SRD" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "زیگ زیمبابوی") == "cur:ZWG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "zwg") == "cur:ZWG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "طلا") == null,
            "db1937d25: dollar backlog canonical labels");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "پوند فالکلند") == "cur:FKP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "fkp") == "cur:FKP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پوند جبل‌الطارق") == "cur:GIP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "gip") == "cur:GIP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پوند سنت هلنا") == "cur:SHP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "shp") == "cur:SHP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "روپیه موریس") == "cur:MUR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "mur") == "cur:MUR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "روپیه سیشل") == "cur:SCR" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "scr") == "cur:SCR",
            "db1937d25: pound/rupee backlog canonical labels");
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "دالر گویانا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "زیگ زیمبابوی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "پوند جبل‌الطارق")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "روپیه سیشل")) != null &&
              AccountingSemantics.IsCurrencyChoice("gyd") &&
              AccountingSemantics.IsCurrencyChoice("zwg") &&
              AccountingSemantics.IsCurrencyChoice("shp") &&
              AccountingSemantics.IsCurrencyChoice("mur"),
            "db1937d25: backlog choice splits");
        Check(Decimals("(دالر گویانا)") == 2 &&
              Decimals("(دالر جزایر سلیمان)") == 2 &&
              Decimals("(زیگ زیمبابوی)") == 2 &&
              Decimals("(پوند فالکلند)") == 2 &&
              Decimals("(پوند سنت هلنا)") == 2 &&
              Decimals("(روپیه موریس)") == 2 &&
              Decimals("(روپیه سیشل)") == 2,
            "db1937d25: backlog currencies keep cents",
            Convert.ToString(Decimals("(زیگ زیمبابوی)")));
    }

    private static void StatusVocabulary()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "محروم", "ممنوع", "revoked",
                "blacklisted", "defaulted", "charged-off",
                "charged off", "chargeback", "delisted"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db1937d25: revoked/blacklisted/defaulted excluded",
            string.Join(",", excluded));
    }

    private static string ThrowsMessage(Action action)
    {
        try { action(); return null; }
        catch (ArgumentException ex) { return ex.Message; }
    }

    private static void EarlyStepBudget()
    {
        // Over-budget content must be refused by count before
        // compiling (and before a late item's own error): the
        // compilers built every step first, so a huge deck /
        // document duplicated all content in memory and only
        // then hit the step budget (240 compiled steps
        // since db0107d26 fresh segments pass the 36 wall).
        var sections = new JArray();
        for (int i = 0; i < 200; i++)
            sections.Add(new JObject
                { ["heading"] = "h" + i, ["body"] = "b" });
        sections[50] = "not-an-object";
        string msg = ThrowsMessage(() =>
            DocumentCompiler.CompileWordSections("t", sections, false));
        Check(msg != null && msg.Contains("Split"),
            "db1937d25: Word sections budget refused early", msg);

        var paragraphs = new JArray();
        for (int i = 0; i < 300; i++)
            paragraphs.Add(new JObject
                { ["text"] = "p" + i, ["role"] = "body" });
        paragraphs[50] = "not-an-object";
        msg = ThrowsMessage(() =>
            DocumentCompiler.CompileWordParagraphs(paragraphs, false));
        Check(msg != null && msg.Contains("Split"),
            "db1937d25: Word paragraphs budget refused early", msg);

        var slides = new JArray();
        for (int i = 0; i < 300; i++)
            slides.Add(new JObject { ["title"] = "s" + i });
        slides[50] = "not-an-object";
        msg = ThrowsMessage(() =>
            DocumentCompiler.CompileDeck(slides, 1));
        Check(msg != null && msg.Contains("Split"),
            "db1937d25: deck budget refused early", msg);

        // At-budget content still compiles: 17 sections =
        // 35 steps, 36 paragraphs, 36 slides.
        var okSections = new JArray();
        for (int i = 0; i < 17; i++)
            okSections.Add(new JObject
                { ["heading"] = "h" + i, ["body"] = "b" });
        Check(DocumentCompiler.CompileWordSections(
                "t", okSections, false).Count == 35,
            "db1937d25: 17 Word sections still compile");
    }
}
