using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// db1507d25 (2026-12-25 15:07 Kabul, database/Word/PPT lane):
// 14:37 backlog — other francs (CDF/DJF/KMF...) were
// qualifier-only by design, i.e. فرانک کنگو collapsed under CHF;
// 2 excelcaps fails (shape.visible Edit risk sync, journal
// destination snapshot wiring). Fresh: peso family
// unrecognised/collapsing, Dari resigned/scrapped/out-of-service
// status vocabulary. COM itself is unprovable on Linux.
internal static class BughuntDb1507d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        OtherFrancs();
        PesoFamily();
        StatusVocabulary();
        ExcelCapsBacklog();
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

    private static void OtherFrancs()
    {
        // Every qualified franc collapsed under CHF (bare فرانک).
        Check(SameCodes("مبلغ (فرانک کنگو)", "CDF") &&
              SameCodes("مبلغ (فرانک جیبوتی)", "DJF") &&
              SameCodes("مبلغ (فرانک کومور)", "KMF"),
            "db1507d25: Congolese/Djiboutian/Comorian franc",
            Codes("مبلغ (فرانک کنگو)"));
        Check(SameCodes("مبلغ (فرانک بوروندی)", "BIF") &&
              SameCodes("مبلغ (فرانک رواندا)", "RWF") &&
              SameCodes("مبلغ (فرانک گینه)", "GNF") &&
              SameCodes("مبلغ (فرانک اقیانوسیه)", "XPF"),
            "db1507d25: Burundian/Rwandan/Guinean/CFP franc",
            Codes("مبلغ (فرانک بوروندی)"));
        Check(SameCodes("Amount (Congolese franc)", "CDF") &&
              SameCodes("مبلغ (DJF)", "DJF") &&
              SameCodes("مبلغ (فرانک جزایر قمر)", "KMF"),
            "db1507d25: franc en/code/قمر forms",
            Codes("Amount (Congolese franc)"));
        Check(SameCodes("مبلغ (فرانک)", "CHF") &&
              SameCodes("مبلغ (فرانک سوئیس)", "CHF"),
            "db1507d25: bare/Swiss franc stays CHF");
        Check(SameCodes("مبلغ (فرانک کنگو و فرانک)", "CDF", "CHF"),
            "db1507d25: qualified+bare franc keeps both",
            Codes("مبلغ (فرانک کنگو و فرانک)"));
        Check(SameCodes(
                "مبلغ (فرانک آفریقای مرکزی و فرانک کنگو)",
                "XAF", "CDF"),
            "db1507d25: XAF+CDF heading names no CHF",
            Codes("مبلغ (فرانک آفریقای مرکزی و فرانک کنگو)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "فرانک جیبوتی")) != null &&
              AccountingSemantics.IsCurrencyChoice("فرانک کومور"),
            "db1507d25: AFN/DJF splits, KMF is currency choice");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "فرانک کنگو") == "cur:CDF" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "فرانک کنگو") !=
              AccountingSemantics.CanonicalDimensionChoice("فرانک"),
            "db1507d25: CDF synonym, not CHF synonym");
        // ISO minor units: CDF 2, DJF/KMF/BIF/RWF/GNF/XPF 0.
        Check(Decimals("(فرانک کنگو)") == 2 &&
              Decimals("(فرانک جیبوتی)") == 0 &&
              Decimals("(فرانک کومور)") == 0,
            "db1507d25: CDF cents, DJF/KMF whole units",
            Convert.ToString(Decimals("(فرانک کنگو)")) + "/" +
            Convert.ToString(Decimals("(فرانک جیبوتی)")));
        Check(Format("مبلغ (فرانک جیبوتی)") != null &&
              !Format("مبلغ (فرانک جیبوتی)").Contains(".00") &&
              Format("مبلغ (فرانک کنگو)") != null &&
              Format("مبلغ (فرانک کنگو)").Contains(".00"),
            "db1507d25: DJF display whole, CDF keeps decimals",
            Format("مبلغ (فرانک جیبوتی)"));
    }

    private static void PesoFamily()
    {
        Check(SameCodes("مبلغ (پزو مکزیک)", "MXN") &&
              SameCodes("مبلغ (پزو فیلیپین)", "PHP") &&
              SameCodes("مبلغ (پزو شیلی)", "CLP"),
            "db1507d25: Mexican/Philippine/Chilean peso",
            Codes("مبلغ (پزو مکزیک)"));
        Check(SameCodes("مبلغ (پزو کلمبیا)", "COP") &&
              SameCodes("مبلغ (پزو آرژانتین)", "ARS") &&
              SameCodes("Amount (Mexican peso)", "MXN"),
            "db1507d25: Colombian/Argentine peso",
            Codes("مبلغ (پزو کلمبیا)"));
        Check(SameCodes("مبلغ (پزو)", "PESO"),
            "db1507d25: bare پزو is ambiguous PESO",
            Codes("مبلغ (پزو)"));
        Check(SameCodes("مبلغ (پزو مکزیک و پزو)", "MXN", "PESO") &&
              SameCodes("مبلغ (پزو مکزیک و پزو شیلی)",
                  "MXN", "CLP"),
            "db1507d25: mixed peso headings keep parts",
            Codes("مبلغ (پزو مکزیک و پزو)"));
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "پزو مکزیک")) != null &&
              AccountingSemantics.IsCurrencyChoice("پزو"),
            "db1507d25: AFN/MXN splits, پزو is currency choice");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "پزو شیلی") == "cur:CLP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پزو") == "cur:PESO",
            "db1507d25: CLP/PESO canonical labels");
        // ISO minor units: CLP 0, the rest 2.
        Check(Decimals("(پزو شیلی)") == 0 &&
              Decimals("(پزو مکزیک)") == 2,
            "db1507d25: CLP whole units, MXN cents",
            Convert.ToString(Decimals("(پزو شیلی)")) + "/" +
            Convert.ToString(Decimals("(پزو مکزیک)")));
        Check(Format("مبلغ (پزو شیلی)") != null &&
              !Format("مبلغ (پزو شیلی)").Contains(".00"),
            "db1507d25: CLP display has no decimals",
            Format("مبلغ (پزو شیلی)"));
    }

    private static void StatusVocabulary()
    {
        // Resigned (مستعفی) / scrapped / out-of-service rows
        // entered money totals while استعفا/از کار افتاده were
        // excluded; concatenated برکنارشده typing matched nothing.
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "معتبر", "مستعفی", "اسقاطی",
                "از رده خارج‌شده", "فاقد اعتبار", "ضایع‌شده",
                "برکنارشده", "منفکشده",
                "scrapped", "decommissioned", "written-off",
                "uncollectible"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(excluded.Contains("مستعفی") &&
              excluded.Contains("اسقاطی") &&
              excluded.Contains("از رده خارج‌شده") &&
              excluded.Contains("فاقد اعتبار") &&
              excluded.Contains("ضایع‌شده") &&
              excluded.Contains("برکنارشده") &&
              excluded.Contains("منفکشده") &&
              excluded.Contains("scrapped") &&
              excluded.Contains("decommissioned") &&
              excluded.Contains("written-off") &&
              excluded.Contains("uncollectible") &&
              !excluded.Contains("فعال") &&
              !excluded.Contains("معتبر"),
            "db1507d25: Dari resigned/scrapped status excluded",
            string.Join(",", excluded));
    }

    private static void ExcelCapsBacklog()
    {
        // shape.visible is a hide operation: ToolRisk confirms
        // it in Edit, so the Excel catalog must flag it too
        // (the risk-sync contract the excelcaps lane pins).
        var entry = ExcelCapabilityPlan.Find("shape.visible");
        bool confirms = AgentModePolicy.RequiresConfirmation(
            AgentMode.Edit, "execute_office_capability",
            "{\"capability\":\"shape.visible\",\"args\":" +
            "{\"shape\":\"Box1\",\"visible\":false}}");
        Check(entry != null && confirms == entry.HighRisk,
            "db1507d25: shape.visible risk sync in Edit",
            "confirms=" + confirms + " highRisk=" +
            (entry == null ? "null" : entry.HighRisk.ToString()));
    }
}
