using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db0437d26 (2026-12-26 04:37 Kabul, database lane):
// backlog legacy ADF/ADP (backlog said ADL — no such
// currency code; Andorran franc is ADF), YUM/YUD,
// RUR/BYB/BYR, TMM/MZM/AON/AOR/SDD/SRG/MGF named none
// or collapsed into ESP/CHF/DINAR/RUB/BYN/TMT/MZN/AOA/
// SRD. Fresh: capsized/sunken/incinerated/vanished
// status forms, StageRunner warning-seam throw losing
// the Completed count (journal/rollback counts).
// COM unprovable here.
internal static class BughuntDb0437d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        Andorra();
        YugoslavSudan();
        RubleFamily();
        OldRedenominations();
        CanonicalLegacy();
        ChoiceAndDecimals();
        StatusForms();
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

    private static void Andorra()
    {
        // ADF (Andorran franc) collapsed into CHF;
        // ADP (Andorran peseta) into ESP.
        Check(SameCodes("مبلغ (فرانک آندورا)", "ADF") &&
              SameCodes("مبلغ (فرانک آندورایی)", "ADF") &&
              SameCodes("Amount (Andorran franc)", "ADF") &&
              SameCodes("مبلغ (ADF)", "ADF") &&
              SameCodes("مبلغ (فرانک)", "CHF") &&
              SameCodes("مبلغ (فرانک آندورا و فرانک)",
                  "ADF", "CHF"),
            "db0437d26: ADF Andorran franc, not CHF",
            Codes("مبلغ (فرانک آندورا)"));
        Check(SameCodes("مبلغ (پزتا آندورا)", "ADP") &&
              SameCodes("مبلغ (پزتای آندورایی)", "ADP") &&
              SameCodes("Amount (Andorran peseta)", "ADP") &&
              SameCodes("مبلغ (ADP)", "ADP") &&
              SameCodes("مبلغ (پزتا)", "ESP") &&
              SameCodes("مبلغ (پزتا آندورا و پزتا)",
                  "ADP", "ESP") &&
              SameCodes("مبلغ (پزتای آندورایی و پزتا اسپانیا)",
                  "ADP", "ESP"),
            "db0437d26: ADP Andorran peseta, not ESP",
            Codes("مبلغ (پزتا آندورا)"));
    }

    private static void YugoslavSudan()
    {
        // YUM (Yugoslav dinar) read as generic DINAR;
        // YUD (old Yugoslav dinar) likewise. Bare دینار
        // stays the ambiguous DINAR.
        Check(SameCodes("مبلغ (دینار یوگسلاوی)", "YUM") &&
              SameCodes("Amount (Yugoslav dinar)", "YUM") &&
              SameCodes("مبلغ (YUM)", "YUM") &&
              SameCodes("مبلغ (دینار قدیم یوگسلاوی)", "YUD") &&
              SameCodes("Amount (old Yugoslav dinar)", "YUD") &&
              SameCodes("مبلغ (YUD)", "YUD") &&
              SameCodes("مبلغ (دینار)", "DINAR") &&
              SameCodes("مبلغ (دینار یوگسلاوی و دینار)",
                  "YUM", "DINAR") &&
              SameCodes(
                  "مبلغ (دینار یوگسلاوی و دینار قدیم یوگسلاوی)",
                  "YUM", "YUD"),
            "db0437d26: YUM/YUD Yugoslav dinar",
            Codes("مبلغ (دینار یوگسلاوی)") + "/" +
            Codes("مبلغ (دینار قدیم یوگسلاوی)"));
        // SDD (Sudanese dinar) read as generic DINAR;
        // پوند سودان stays SDG.
        Check(SameCodes("مبلغ (دینار سودان)", "SDD") &&
              SameCodes("مبلغ (دینار سودانی)", "SDD") &&
              SameCodes("Amount (Sudanese dinar)", "SDD") &&
              SameCodes("مبلغ (SDD)", "SDD") &&
              SameCodes("مبلغ (پوند سودان)", "SDG") &&
              SameCodes("مبلغ (دینار سودان و دینار)",
                  "SDD", "DINAR"),
            "db0437d26: SDD Sudanese dinar, not DINAR",
            Codes("مبلغ (دینار سودان)"));
    }

    private static void RubleFamily()
    {
        // RUR (pre-1998 Russian ruble) collapsed into
        // RUB; BYR (2000-2016 Belarusian) and BYB
        // (1994 Belarusian) into BYN.
        Check(SameCodes("مبلغ (روبل قدیم روسیه)", "RUR") &&
              SameCodes("مبلغ (روبل قدیم)", "RUR") &&
              SameCodes("Amount (old Russian ruble)", "RUR") &&
              SameCodes("Amount (old ruble)", "RUR") &&
              SameCodes("مبلغ (RUR)", "RUR") &&
              SameCodes("مبلغ (روبل)", "RUB") &&
              SameCodes("مبلغ (روبل قدیم و روبل)",
                  "RUR", "RUB") &&
              SameCodes("مبلغ (روبل شوروی)", "SUR"),
            "db0437d26: RUR old Russian ruble, not RUB",
            Codes("مبلغ (روبل قدیم روسیه)"));
        Check(SameCodes("مبلغ (روبل قدیم بلاروس)", "BYR") &&
              SameCodes("Amount (old Belarusian ruble)",
                  "BYR") &&
              SameCodes("مبلغ (BYR)", "BYR") &&
              SameCodes("مبلغ (روبل بلاروس ۱۹۹۴)", "BYB") &&
              SameCodes("Amount (Belarusian ruble 1994)",
                  "BYB") &&
              SameCodes("مبلغ (BYB)", "BYB") &&
              SameCodes("مبلغ (روبل بلاروس)", "BYN") &&
              SameCodes("مبلغ (روبل قدیم بلاروس و روبل بلاروس)",
                  "BYR", "BYN") &&
              SameCodes("مبلغ (روبل بلاروس ۱۹۹۴ و روبل بلاروس)",
                  "BYB", "BYN"),
            "db0437d26: BYB/BYR old Belarusian, not BYN",
            Codes("مبلغ (روبل قدیم بلاروس)") + "/" +
            Codes("مبلغ (روبل بلاروس ۱۹۹۴)"));
    }

    private static void OldRedenominations()
    {
        // TMM (pre-2009 Turkmen manat) collapsed into
        // TMT; MZM (pre-2006 metical) into MZN.
        Check(SameCodes("مبلغ (منات قدیم ترکمنستان)", "TMM") &&
              SameCodes("Amount (old Turkmen manat)", "TMM") &&
              SameCodes("مبلغ (TMM)", "TMM") &&
              SameCodes("مبلغ (منات ترکمنستان)", "TMT") &&
              SameCodes("مبلغ (منات)", "MANAT") &&
              SameCodes(
                  "مبلغ (منات قدیم ترکمنستان و منات ترکمنستان)",
                  "TMM", "TMT") &&
              SameCodes("مبلغ (منات قدیم ترکمنستان و منات)",
                  "TMM", "MANAT"),
            "db0437d26: TMM old Turkmen manat, not TMT",
            Codes("مبلغ (منات قدیم ترکمنستان)"));
        Check(SameCodes("مبلغ (متیکال قدیم موزامبیک)", "MZM") &&
              SameCodes("مبلغ (متیکال قدیم)", "MZM") &&
              SameCodes("Amount (old Mozambican metical)",
                  "MZM") &&
              SameCodes("Amount (old metical)", "MZM") &&
              SameCodes("مبلغ (MZM)", "MZM") &&
              SameCodes("مبلغ (متیکال)", "MZN") &&
              SameCodes("مبلغ (متیکال قدیم و متیکال)",
                  "MZM", "MZN"),
            "db0437d26: MZM old metical, not MZN",
            Codes("مبلغ (متیکال قدیم موزامبیک)"));
        // AON (new kwanza) / AOR (kwanza reajustado)
        // collapsed into AOA.
        Check(SameCodes("مبلغ (کوانزای جدید آنگولا)", "AON") &&
              SameCodes("مبلغ (کوانزا جدید)", "AON") &&
              SameCodes("Amount (new kwanza)", "AON") &&
              SameCodes("Amount (novo kwanza)", "AON") &&
              SameCodes("مبلغ (AON)", "AON") &&
              SameCodes("مبلغ (کوانزای تعدیل‌شده آنگولا)",
                  "AOR") &&
              SameCodes("مبلغ (کوانزا تعدیل شده)", "AOR") &&
              SameCodes("Amount (kwanza reajustado)", "AOR") &&
              SameCodes("Amount (readjusted kwanza)", "AOR") &&
              SameCodes("مبلغ (AOR)", "AOR") &&
              SameCodes("مبلغ (کوانزا)", "AOA") &&
              SameCodes("مبلغ (کوانزا جدید و کوانزا)",
                  "AON", "AOA") &&
              SameCodes("مبلغ (کوانزا تعدیل شده و کوانزا جدید)",
                  "AOR", "AON"),
            "db0437d26: AON/AOR kwanza variants, not AOA",
            Codes("مبلغ (کوانزای جدید آنگولا)") + "/" +
            Codes("مبلغ (کوانزای تعدیل‌شده آنگولا)"));
        // SRG (Surinamese guilder) named none (bare
        // گیلدر is a trap); MGF (Malagasy franc) read
        // as CHF.
        Check(SameCodes("مبلغ (گیلدر سورینام)", "SRG") &&
              SameCodes("مبلغ (گیلدر سورینامی)", "SRG") &&
              SameCodes("Amount (Surinamese guilder)", "SRG") &&
              SameCodes("مبلغ (SRG)", "SRG") &&
              SameCodes("مبلغ (گیلدر)") &&
              SameCodes("مبلغ (دالر سورینام)", "SRD") &&
              SameCodes("مبلغ (گیلدر سورینام و گیلدر هالند)",
                  "SRG", "NLG"),
            "db0437d26: SRG Surinamese guilder",
            Codes("مبلغ (گیلدر سورینام)"));
        Check(SameCodes("مبلغ (فرانک ماداگاسکار)", "MGF") &&
              SameCodes("Amount (Malagasy franc)", "MGF") &&
              SameCodes("مبلغ (MGF)", "MGF") &&
              SameCodes("مبلغ (آریاری ماداگاسکار)", "MGA") &&
              SameCodes("مبلغ (فرانک ماداگاسکار و فرانک)",
                  "MGF", "CHF"),
            "db0437d26: MGF Malagasy franc, not CHF",
            Codes("مبلغ (فرانک ماداگاسکار)"));
    }

    private static void CanonicalLegacy()
    {
        Check(Canon("فرانک آندورا") == "cur:ADF" &&
              Canon("فرانک آندورایی") == "cur:ADF" &&
              Canon("andorran franc") == "cur:ADF" &&
              Canon("adf") == "cur:ADF" &&
              Canon("پزتا آندورا") == "cur:ADP" &&
              Canon("پزتای آندورایی") == "cur:ADP" &&
              Canon("andorran peseta") == "cur:ADP" &&
              Canon("adp") == "cur:ADP" &&
              Canon("دینار یوگسلاوی") == "cur:YUM" &&
              Canon("yugoslav dinar") == "cur:YUM" &&
              Canon("yum") == "cur:YUM" &&
              Canon("دینار قدیم یوگسلاوی") == "cur:YUD" &&
              Canon("old yugoslav dinar") == "cur:YUD" &&
              Canon("yud") == "cur:YUD" &&
              Canon("دینار سودان") == "cur:SDD" &&
              Canon("sudanese dinar") == "cur:SDD" &&
              Canon("sdd") == "cur:SDD",
            "db0437d26: ADF/ADP/YUM/YUD/SDD canonical",
            string.Join(",", new[]
            {
                Canon("فرانک آندورا"), Canon("پزتا آندورا"),
                Canon("دینار یوگسلاوی"), Canon("دینار سودان")
            }));
        Check(Canon("روبل قدیم روسیه") == "cur:RUR" &&
              Canon("روبل قدیم") == "cur:RUR" &&
              Canon("old russian ruble") == "cur:RUR" &&
              Canon("old ruble") == "cur:RUR" &&
              Canon("rur") == "cur:RUR" &&
              Canon("روبل قدیم بلاروس") == "cur:BYR" &&
              Canon("old belarusian ruble") == "cur:BYR" &&
              Canon("byr") == "cur:BYR" &&
              Canon("روبل بلاروس ۱۹۹۴") == "cur:BYB" &&
              Canon("belarusian ruble 1994") == "cur:BYB" &&
              Canon("byb") == "cur:BYB" &&
              Canon("منات قدیم ترکمنستان") == "cur:TMM" &&
              Canon("old turkmen manat") == "cur:TMM" &&
              Canon("tmm") == "cur:TMM" &&
              Canon("متیکال قدیم موزامبیک") == "cur:MZM" &&
              Canon("متیکال قدیم") == "cur:MZM" &&
              Canon("old metical") == "cur:MZM" &&
              Canon("mzm") == "cur:MZM" &&
              Canon("کوانزای جدید آنگولا") == "cur:AON" &&
              Canon("کوانزا جدید") == "cur:AON" &&
              Canon("new kwanza") == "cur:AON" &&
              Canon("aon") == "cur:AON" &&
              Canon("کوانزای تعدیل‌شده آنگولا") == "cur:AOR" &&
              Canon("کوانزا تعدیل شده") == "cur:AOR" &&
              Canon("kwanza reajustado") == "cur:AOR" &&
              Canon("aor") == "cur:AOR" &&
              Canon("گیلدر سورینام") == "cur:SRG" &&
              Canon("surinamese guilder") == "cur:SRG" &&
              Canon("srg") == "cur:SRG" &&
              Canon("فرانک ماداگاسکار") == "cur:MGF" &&
              Canon("malagasy franc") == "cur:MGF" &&
              Canon("mgf") == "cur:MGF",
            "db0437d26: RUR..MGF canonical labels",
            string.Join(",", new[]
            {
                Canon("روبل قدیم"), Canon("منات قدیم ترکمنستان"),
                Canon("کوانزا جدید"), Canon("فرانک ماداگاسکار")
            }));
    }

    private static void ChoiceAndDecimals()
    {
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "پزتا", "پزتا آندورا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "روبل", "روبل قدیم")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "روبل بلاروس", "روبل قدیم بلاروس")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "کوانزا", "کوانزا جدید")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "دینار", "دینار سودان")) != null &&
              AccountingSemantics.IsCurrencyChoice("adf") &&
              AccountingSemantics.IsCurrencyChoice("adp") &&
              AccountingSemantics.IsCurrencyChoice("yum") &&
              AccountingSemantics.IsCurrencyChoice("yud") &&
              AccountingSemantics.IsCurrencyChoice("rur") &&
              AccountingSemantics.IsCurrencyChoice("byb") &&
              AccountingSemantics.IsCurrencyChoice("byr") &&
              AccountingSemantics.IsCurrencyChoice("tmm") &&
              AccountingSemantics.IsCurrencyChoice("mzm") &&
              AccountingSemantics.IsCurrencyChoice("aon") &&
              AccountingSemantics.IsCurrencyChoice("aor") &&
              AccountingSemantics.IsCurrencyChoice("sdd") &&
              AccountingSemantics.IsCurrencyChoice("srg") &&
              AccountingSemantics.IsCurrencyChoice("mgf") &&
              AccountingSemantics.IsCurrencyChoice(
                  "گیلدر سورینام"),
            "db0437d26: legacy choice splits");
        // Whole-unit exponents: ADP/BYR/AON/AOR/MGF;
        // the rest keep their centimes/kopecks.
        Check(Decimals("(پزتا آندورا)") == 0 &&
              Decimals("(روبل قدیم بلاروس)") == 0 &&
              Decimals("(کوانزا جدید)") == 0 &&
              Decimals("(کوانزا تعدیل شده)") == 0 &&
              Decimals("(فرانک ماداگاسکار)") == 0 &&
              Decimals("(فرانک آندورا)") == 2 &&
              Decimals("(دینار یوگسلاوی)") == 2 &&
              Decimals("(دینار سودان)") == 2 &&
              Decimals("(روبل قدیم)") == 2 &&
              Decimals("(روبل بلاروس ۱۹۹۴)") == 2 &&
              Decimals("(منات قدیم ترکمنستان)") == 2 &&
              Decimals("(متیکال قدیم)") == 2 &&
              Decimals("(گیلدر سورینام)") == 2 &&
              AccountingSemantics.IsWholeUnitCurrency("ADP") &&
              AccountingSemantics.IsWholeUnitCurrency("BYR") &&
              AccountingSemantics.IsWholeUnitCurrency("AON") &&
              AccountingSemantics.IsWholeUnitCurrency("AOR") &&
              AccountingSemantics.IsWholeUnitCurrency("MGF"),
            "db0437d26: legacy decimals by exponent",
            Convert.ToString(Decimals("(پزتا آندورا)")) +
            "/" + Convert.ToString(Decimals("(فرانک آندورا)")));
    }

    private static void StatusForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال",
                "واژگون‌شده", "غرق‌شده", "معدوم", "ناپدید",
                "خاکسترشده",
                "capsized", "sunken", "incinerated",
                "vanished", "ashen"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db0437d26: excluded-status capsized/sunk forms",
            string.Join(",", field.Choices.Skip(1)
                .Where(c => !excluded.Contains(c))));
        // Traps stay counted: repaired/anchored goods
        // and present staff still count.
        var traps = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "تعمیرشده", "لنگرانداخته", "حاضر",
                "repaired", "anchored", "present"
            }
        };
        var trapExcluded =
            AccountingSemantics.ExcludedValuesFor(traps);
        Check(trapExcluded.Length == 0,
            "db0437d26: status traps stay counted",
            string.Join(",", trapExcluded));
    }

    private static void StageRunnerSeams()
    {
        // Journal/rollback counts: a throwing
        // OnWarningContinue seam (plan-order advance)
        // left the warned stage out of Completed while
        // Warnings/Applied counted it, so the partial
        // report contradicted itself.
        var stage = new CompiledStage
        {
            Id = "s1", Description = "table",
            Tool = "create_data_table"
        };
        var runner = new StageRunner
        {
            Apply = s => { },
            Verify = s => Task.FromResult("POSTCONDITIONS FAILED x"),
            OnWarningContinue = s =>
            { throw new InvalidOperationException("journal io"); }
        };
        var result = runner.RunAsync(
            new List<CompiledStage> { stage })
            .GetAwaiter().GetResult();
        Check(result.Applied == 1 &&
              result.Warnings.Count == 1 &&
              result.Completed == 1 &&
              result.Verified == 0 &&
              result.FailedStageId == "s1",
            "db0437d26: warning seam throw keeps counts exact",
            "completed=" + result.Completed +
            " applied=" + result.Applied +
            " warnings=" + result.Warnings.Count +
            " outcome=" + result.Outcome);
    }
}
