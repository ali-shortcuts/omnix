using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db0507d26 (2026-12-26 05:07 Kabul, database lane):
// backlog legacy AFA/ALK/AOK/YUN/YUR/VEF — all six are
// real ISO 4217 historic codes (AFA pre-2003 afghani
// 1000:1, ALK pre-1965 lek, AOK 1977-1990 kwanza,
// YUN 1990-1992 new dinar, YUR 1992-1993 reformed
// dinar, VEF 2008-2018 bolivar fuerte) — named none or
// collapsed into AFN/ALL/AOA/YUM/VES. Fresh: pre-write
// StageRunner seam throws labelled apply_failed though
// no write was attempted (journal/monitor counts).
// COM unprovable here.
internal static class BughuntDb0507d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        OldAfghani();
        OldLekKwanza();
        YugoslavVariants();
        BolivarFuerte();
        CanonicalLegacy();
        ChoiceAndDecimals();
        StageRunnerSeams();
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

    private static string Canon(string choice)
    {
        return AccountingSemantics.CanonicalDimensionChoice(choice);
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

    private static void OldAfghani()
    {
        // AFA (pre-2003 afghani, 1000 AFA = 1 AFN) read
        // as current AFN: old-money totals merged 1000:1.
        Check(SameCodes("مبلغ (افغانی قدیم)", "AFA") &&
              SameCodes("Amount (old afghani)", "AFA") &&
              SameCodes("مبلغ (AFA)", "AFA") &&
              SameCodes("مبلغ (افغانی)", "AFN") &&
              SameCodes("مبلغ (افغانی قدیم و افغانی)",
                  "AFA", "AFN") &&
              SameCodes("Amount (old afghani and afghani)",
                  "AFA", "AFN"),
            "db0507d26: AFA old afghani, not AFN",
            Codes("مبلغ (افغانی قدیم)"));
    }

    private static void OldLekKwanza()
    {
        // ALK (pre-1965 lek) read as ALL; bare لک (spot)
        // still names none.
        Check(SameCodes("مبلغ (لک قدیم آلبانی)", "ALK") &&
              SameCodes("مبلغ (لک قدیم)", "ALK") &&
              SameCodes("Amount (old Albanian lek)", "ALK") &&
              SameCodes("Amount (old lek)", "ALK") &&
              SameCodes("مبلغ (ALK)", "ALK") &&
              SameCodes("مبلغ (لک آلبانی)", "ALL") &&
              SameCodes("Amount (lek)", "ALL") &&
              SameCodes("مبلغ (لک)") &&
              SameCodes("مبلغ (لک قدیم و لک آلبانی)",
                  "ALK", "ALL") &&
              SameCodes("Amount (old lek and lek)",
                  "ALK", "ALL"),
            "db0507d26: ALK old lek, not ALL",
            Codes("مبلغ (لک قدیم آلبانی)"));
        // AOK (1977-1990 kwanza) collapsed into AOA,
        // beside the AON/AOR variants already split.
        Check(SameCodes("مبلغ (کوانزای قدیم آنگولا)", "AOK") &&
              SameCodes("مبلغ (کوانزا قدیم)", "AOK") &&
              SameCodes("Amount (old kwanza)", "AOK") &&
              SameCodes("Amount (old Angolan kwanza)", "AOK") &&
              SameCodes("مبلغ (AOK)", "AOK") &&
              SameCodes("مبلغ (کوانزا)", "AOA") &&
              SameCodes("مبلغ (کوانزا قدیم و کوانزا)",
                  "AOK", "AOA") &&
              SameCodes("مبلغ (کوانزا قدیم و کوانزا جدید)",
                  "AOK", "AON"),
            "db0507d26: AOK old kwanza, not AOA",
            Codes("مبلغ (کوانزای قدیم آنگولا)"));
    }

    private static void YugoslavVariants()
    {
        // YUN (new dinar) / YUR (reformed dinar) read as
        // YUM; bare دینار stays ambiguous DINAR.
        Check(SameCodes("مبلغ (دینار جدید یوگسلاوی)", "YUN") &&
              SameCodes("Amount (Yugoslav new dinar)", "YUN") &&
              SameCodes("Amount (new Yugoslav dinar)", "YUN") &&
              SameCodes("مبلغ (YUN)", "YUN") &&
              SameCodes("مبلغ (دینار اصلاح‌شده یوگسلاوی)",
                  "YUR") &&
              SameCodes("Amount (Yugoslav reformed dinar)",
                  "YUR") &&
              SameCodes("Amount (reformed Yugoslav dinar)",
                  "YUR") &&
              SameCodes("مبلغ (YUR)", "YUR") &&
              SameCodes("مبلغ (دینار یوگسلاوی)", "YUM") &&
              SameCodes("مبلغ (دینار)", "DINAR") &&
              SameCodes(
                  "مبلغ (دینار جدید یوگسلاوی و دینار یوگسلاوی)",
                  "YUN", "YUM") &&
              SameCodes(
                  "مبلغ (دینار اصلاح شده یوگسلاوی و دینار جدید یوگسلاوی)",
                  "YUR", "YUN"),
            "db0507d26: YUN/YUR Yugoslav variants, not YUM",
            Codes("مبلغ (دینار جدید یوگسلاوی)") + "/" +
            Codes("مبلغ (دینار اصلاح‌شده یوگسلاوی)"));
    }

    private static void BolivarFuerte()
    {
        // VEF (bolivar fuerte, 1 VES = 100000 VEF) read
        // as current VES; VEB stays its own legacy code.
        Check(SameCodes("مبلغ (بولیوار قوی)", "VEF") &&
              SameCodes("Amount (bolivar fuerte)", "VEF") &&
              SameCodes("Amount (bolívar fuerte)", "VEF") &&
              SameCodes("مبلغ (VEF)", "VEF") &&
              SameCodes("مبلغ (بولیوار)", "VES") &&
              SameCodes("مبلغ (بولیوار قدیم)", "VEB") &&
              SameCodes("مبلغ (بولیوار قوی و بولیوار)",
                  "VEF", "VES") &&
              SameCodes("مبلغ (بولیوار قوی و بولیوار قدیم)",
                  "VEF", "VEB"),
            "db0507d26: VEF bolivar fuerte, not VES",
            Codes("مبلغ (بولیوار قوی)"));
    }

    private static void CanonicalLegacy()
    {
        Check(Canon("افغانی قدیم") == "cur:AFA" &&
              Canon("old afghani") == "cur:AFA" &&
              Canon("afa") == "cur:AFA" &&
              Canon("لک قدیم آلبانی") == "cur:ALK" &&
              Canon("لک قدیم") == "cur:ALK" &&
              Canon("old albanian lek") == "cur:ALK" &&
              Canon("old lek") == "cur:ALK" &&
              Canon("alk") == "cur:ALK" &&
              Canon("کوانزای قدیم آنگولا") == "cur:AOK" &&
              Canon("کوانزا قدیم") == "cur:AOK" &&
              Canon("old kwanza") == "cur:AOK" &&
              Canon("old angolan kwanza") == "cur:AOK" &&
              Canon("aok") == "cur:AOK",
            "db0507d26: AFA/ALK/AOK canonical",
            string.Join(",", new[]
            {
                Canon("افغانی قدیم"), Canon("لک قدیم"),
                Canon("کوانزا قدیم")
            }));
        Check(Canon("دینار جدید یوگسلاوی") == "cur:YUN" &&
              Canon("yugoslav new dinar") == "cur:YUN" &&
              Canon("new yugoslav dinar") == "cur:YUN" &&
              Canon("yun") == "cur:YUN" &&
              Canon("دینار اصلاح‌شده یوگسلاوی") == "cur:YUR" &&
              Canon("دینار اصلاح شده یوگسلاوی") == "cur:YUR" &&
              Canon("yugoslav reformed dinar") == "cur:YUR" &&
              Canon("reformed yugoslav dinar") == "cur:YUR" &&
              Canon("yur") == "cur:YUR" &&
              Canon("بولیوار قوی") == "cur:VEF" &&
              Canon("bolivar fuerte") == "cur:VEF" &&
              Canon("bolívar fuerte") == "cur:VEF" &&
              Canon("vef") == "cur:VEF",
            "db0507d26: YUN/YUR/VEF canonical",
            string.Join(",", new[]
            {
                Canon("دینار جدید یوگسلاوی"),
                Canon("دینار اصلاح‌شده یوگسلاوی"),
                Canon("بولیوار قوی")
            }));
    }

    private static void ChoiceAndDecimals()
    {
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "افغانی قدیم")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "لک آلبانی", "لک قدیم")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "کوانزا", "کوانزا قدیم")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "دینار یوگسلاوی", "دینار جدید یوگسلاوی"))
                  != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "بولیوار", "بولیوار قوی")) != null &&
              AccountingSemantics.IsCurrencyChoice("afa") &&
              AccountingSemantics.IsCurrencyChoice("alk") &&
              AccountingSemantics.IsCurrencyChoice("aok") &&
              AccountingSemantics.IsCurrencyChoice("yun") &&
              AccountingSemantics.IsCurrencyChoice("yur") &&
              AccountingSemantics.IsCurrencyChoice("vef") &&
              AccountingSemantics.IsCurrencyChoice("لک قدیم"),
            "db0507d26: legacy choice splits");
        // All six keep 2-decimal minor units; AFA must
        // not inherit AFN whole-unit rounding through
        // the افغانی substring.
        Check(Decimals("(افغانی قدیم)") == 2 &&
              Decimals("(افغانی)") == 0 &&
              Decimals("(لک قدیم)") == 2 &&
              Decimals("(کوانزا قدیم)") == 2 &&
              Decimals("(دینار جدید یوگسلاوی)") == 2 &&
              Decimals("(دینار اصلاح شده یوگسلاوی)") == 2 &&
              Decimals("(بولیوار قوی)") == 2 &&
              !AccountingSemantics.IsWholeUnitCurrency("AFA") &&
              !AccountingSemantics.IsWholeUnitCurrency("VEF"),
            "db0507d26: legacy decimals by exponent",
            Convert.ToString(Decimals("(افغانی قدیم)")) +
            "/" + Convert.ToString(Decimals("(بولیوار قوی)")));
    }

    private static void StageRunnerSeams()
    {
        // Journal/rollback counts: a pre-write seam throw
        // (plan check / reveal / pace) was labelled
        // apply_failed in outcome + end particle though
        // Attempted stayed 0 and no write ran, so the
        // monitor/partial report claimed a write failure
        // (and a possibly-created sheet) that never was.
        var stage = new CompiledStage
        {
            Id = "s1", Description = "table",
            Tool = "create_data_table"
        };
        var ends = new List<string>();
        var planThrow = new StageRunner
        {
            BeforeWrite = s =>
            { throw new InvalidOperationException("plan io"); },
            Apply = s => { },
            OnStageEnd = (s, ms, outcome) => ends.Add(outcome)
        }.RunAsync(new List<CompiledStage> { stage })
            .GetAwaiter().GetResult();
        var paceThrow = new StageRunner
        {
            Pace = () => { throw new InvalidOperationException("pace io"); },
            Apply = s => { },
            OnStageEnd = (s, ms, outcome) => ends.Add(outcome)
        }.RunAsync(new List<CompiledStage> { stage })
            .GetAwaiter().GetResult();
        Check(planThrow.Outcome == StageRunOutcome.Rejected &&
              planThrow.Attempted == 0 &&
              !planThrow.FailedStageMayHaveApplied &&
              paceThrow.Outcome == StageRunOutcome.Rejected &&
              paceThrow.Attempted == 0 &&
              ends.Count == 2 && ends.All(o => o == "rejected"),
            "db0507d26: pre-write seam throw is rejected, not apply_failed",
            planThrow.Outcome + "/" + paceThrow.Outcome +
            "/" + string.Join(",", ends));
        // A real apply throw keeps apply_failed.
        var applyThrow = new StageRunner
        {
            Apply = s =>
            { throw new InvalidOperationException("COM busy"); }
        }.RunAsync(new List<CompiledStage> { stage })
            .GetAwaiter().GetResult();
        Check(applyThrow.Outcome ==
                  StageRunOutcome.ApplyFailed &&
              applyThrow.Attempted == 1 &&
              applyThrow.FailedStageMayHaveApplied,
            "db0507d26: real apply throw stays apply_failed",
            applyThrow.Outcome.ToString());
    }
}
