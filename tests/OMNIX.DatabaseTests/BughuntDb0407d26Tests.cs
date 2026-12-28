using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db0407d26 (2026-12-26 04:07 Kabul, database/Word/PPT lane):
// backlog pre-euro/legacy FIM/IEP/LUF/MTL/CYP/SIT/SKK/EEK/
// LVL/LTL/SUR/CSK/ROL/BGL named none or collapsed into
// GBP/CHF/TRY/CZK/RUB/RON/BGN (slovak/czechoslovak koruna
// read as CZK, old leu/lev as RON/BGN). Fresh: more fa
// adjective canonical forms (نیپالی/مقدونیایی labels too),
// burst/damp/crushed status forms, template option keys
// accepted case-insensitively then dropped by exact lookup
// and title silently ignored beside paragraphs/slides,
// folded (Arabic-keyboard/ZWNJ) duplicate sheet/field/
// metric labels, capacity "2,00"/"2e2" coerced to 200.
// COM unprovable here.
internal static class BughuntDb0407d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        PreEuroBatch1();
        PreEuroBatch2();
        LegacyBatch();
        CanonicalLegacy();
        ChoiceAndDecimals();
        FaAdjectiveCanonical();
        StatusForms();
        TemplateOptions();
        SpecValidation();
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

    private static void PreEuroBatch1()
    {
        // FIM (Finnish markka) named none; bare مارکا is
        // a trap beside مارک آلمان (DEM).
        Check(SameCodes("مبلغ (مارکا فنلند)", "FIM") &&
              SameCodes("مبلغ (مارکای فنلندی)", "FIM") &&
              SameCodes("Amount (Finnish markka)", "FIM") &&
              SameCodes("Amount (markka)", "FIM") &&
              SameCodes("مبلغ (FIM)", "FIM") &&
              SameCodes("مبلغ (مارکا)") &&
              SameCodes("مبلغ (مارکا فنلند و مارک آلمان)",
                  "FIM", "DEM"),
            "db0407d26: FIM Finnish markka, bare trap",
            Codes("مبلغ (مارکا فنلند)"));
        // IEP (Irish pound/punt) collapsed into GBP.
        Check(SameCodes("مبلغ (پوند ایرلند)", "IEP") &&
              SameCodes("مبلغ (پوند ایرلندی)", "IEP") &&
              SameCodes("مبلغ (پونت ایرلند)", "IEP") &&
              SameCodes("Amount (Irish pound)", "IEP") &&
              SameCodes("Amount (Irish punt)", "IEP") &&
              SameCodes("مبلغ (IEP)", "IEP") &&
              SameCodes("مبلغ (پوند)", "GBP") &&
              SameCodes("Amount (punt)") &&
              SameCodes("مبلغ (پوند ایرلند و پوند)",
                  "IEP", "GBP"),
            "db0407d26: IEP Irish pound, not GBP",
            Codes("مبلغ (پوند ایرلند)"));
        // LUF (Luxembourg franc) collapsed into CHF.
        Check(SameCodes("مبلغ (فرانک لوکزامبورگ)", "LUF") &&
              SameCodes("مبلغ (فرانک لوکزامبورگی)", "LUF") &&
              SameCodes("Amount (Luxembourg franc)", "LUF") &&
              SameCodes("مبلغ (LUF)", "LUF") &&
              SameCodes("مبلغ (فرانک)", "CHF") &&
              SameCodes("مبلغ (فرانک لوکزامبورگ و فرانک)",
                  "LUF", "CHF"),
            "db0407d26: LUF Luxembourg franc, not CHF",
            Codes("مبلغ (فرانک لوکزامبورگ)"));
        // MTL (Maltese lira) collapsed into TRY.
        Check(SameCodes("مبلغ (لیره مالت)", "MTL") &&
              SameCodes("مبلغ (لیره مالتی)", "MTL") &&
              SameCodes("Amount (Maltese lira)", "MTL") &&
              SameCodes("مبلغ (MTL)", "MTL") &&
              SameCodes("مبلغ (لیره)", "TRY") &&
              SameCodes("مبلغ (لیره مالت و لیره)",
                  "MTL", "TRY"),
            "db0407d26: MTL Maltese lira, not TRY",
            Codes("مبلغ (لیره مالت)"));
        // CYP (Cyprus pound) collapsed into GBP.
        Check(SameCodes("مبلغ (پوند قبرس)", "CYP") &&
              SameCodes("مبلغ (پوند قبرسی)", "CYP") &&
              SameCodes("Amount (Cyprus pound)", "CYP") &&
              SameCodes("Amount (Cypriot pound)", "CYP") &&
              SameCodes("مبلغ (CYP)", "CYP") &&
              SameCodes("مبلغ (پوند قبرس و پوند)",
                  "CYP", "GBP"),
            "db0407d26: CYP Cyprus pound, not GBP",
            Codes("مبلغ (پوند قبرس)"));
    }

    private static void PreEuroBatch2()
    {
        // SIT (Slovenian tolar) named none; تولار/tolar
        // are unique names.
        Check(SameCodes("مبلغ (تولار اسلوونی)", "SIT") &&
              SameCodes("مبلغ (تولار اسلوونیایی)", "SIT") &&
              SameCodes("Amount (Slovenian tolar)", "SIT") &&
              SameCodes("مبلغ (تولار)", "SIT") &&
              SameCodes("Amount (tolar)", "SIT") &&
              SameCodes("مبلغ (SIT)", "SIT"),
            "db0407d26: SIT Slovenian tolar",
            Codes("مبلغ (تولار اسلوونی)"));
        // SKK (Slovak koruna): کرون اسلواکی named none,
        // "Slovak koruna" read as CZK (bare koruna rule).
        Check(SameCodes("مبلغ (کرون اسلواکی)", "SKK") &&
              SameCodes("Amount (Slovak koruna)", "SKK") &&
              SameCodes("مبلغ (SKK)", "SKK") &&
              SameCodes("مبلغ (کرون چک)", "CZK") &&
              SameCodes("Amount (koruna)", "CZK") &&
              SameCodes("Amount (Slovak koruna and koruna)",
                  "SKK", "CZK") &&
              SameCodes("مبلغ (کرون اسلواکی و کرون)",
                  "SKK", "KRONE"),
            "db0407d26: SKK Slovak koruna, not CZK",
            Codes("Amount (Slovak koruna)") + "/" +
            Codes("مبلغ (کرون اسلواکی)"));
        // EEK (Estonian kroon) named none.
        Check(SameCodes("مبلغ (کرون استونی)", "EEK") &&
              SameCodes("مبلغ (کرون استونیایی)", "EEK") &&
              SameCodes("Amount (Estonian kroon)", "EEK") &&
              SameCodes("Amount (kroon)", "EEK") &&
              SameCodes("مبلغ (EEK)", "EEK") &&
              SameCodes("مبلغ (کرون استونی و کرون)",
                  "EEK", "KRONE"),
            "db0407d26: EEK Estonian kroon",
            Codes("مبلغ (کرون استونی)"));
        // LVL (Latvian lats) / LTL (Lithuanian litas).
        Check(SameCodes("مبلغ (لاتس لتونی)", "LVL") &&
              SameCodes("مبلغ (لاتس لتونیایی)", "LVL") &&
              SameCodes("Amount (Latvian lats)", "LVL") &&
              SameCodes("Amount (lats)", "LVL") &&
              SameCodes("مبلغ (LVL)", "LVL") &&
              SameCodes("مبلغ (لیتاس لیتوانی)", "LTL") &&
              SameCodes("مبلغ (لیتاس لیتوانیایی)", "LTL") &&
              SameCodes("Amount (Lithuanian litas)", "LTL") &&
              SameCodes("Amount (litas)", "LTL") &&
              SameCodes("مبلغ (LTL)", "LTL"),
            "db0407d26: LVL lats / LTL litas",
            Codes("مبلغ (لاتس لتونی)") + "/" +
            Codes("مبلغ (لیتاس لیتوانی)"));
    }

    private static void LegacyBatch()
    {
        // SUR (Soviet ruble) collapsed into RUB.
        Check(SameCodes("مبلغ (روبل شوروی)", "SUR") &&
              SameCodes("مبلغ (روبل اتحاد شوروی)", "SUR") &&
              SameCodes("Amount (Soviet ruble)", "SUR") &&
              SameCodes("Amount (Soviet rouble)", "SUR") &&
              SameCodes("مبلغ (SUR)", "SUR") &&
              SameCodes("مبلغ (روبل)", "RUB") &&
              SameCodes("مبلغ (روبل بلاروس)", "BYN") &&
              SameCodes("مبلغ (روبل شوروی و روبل)",
                  "SUR", "RUB"),
            "db0407d26: SUR Soviet ruble, not RUB",
            Codes("مبلغ (روبل شوروی)"));
        // CSK (Czechoslovak koruna): چک hides inside
        // چکسلواکی, so it read as CZK.
        Check(SameCodes("مبلغ (کرون چکسلواکی)", "CSK") &&
              SameCodes("Amount (Czechoslovak koruna)",
                  "CSK") &&
              SameCodes("مبلغ (CSK)", "CSK") &&
              SameCodes("مبلغ (کرون چک)", "CZK") &&
              SameCodes("مبلغ (کرون چکسلواکی و کرون چک)",
                  "CSK", "CZK") &&
              SameCodes("مبلغ (کرون چکسلواکی و کرون)",
                  "CSK", "KRONE"),
            "db0407d26: CSK Czechoslovak koruna, not CZK",
            Codes("مبلغ (کرون چکسلواکی)"));
        // ROL (old Romanian leu, 10000:1 redenomination)
        // read as RON/LEU.
        Check(SameCodes("مبلغ (لئو قدیم)", "ROL") &&
              SameCodes("مبلغ (لئو قدیم رومانی)", "ROL") &&
              SameCodes("مبلغ (لئوی قدیم)", "ROL") &&
              SameCodes("Amount (old Romanian leu)", "ROL") &&
              SameCodes("Amount (old leu)", "ROL") &&
              SameCodes("مبلغ (ROL)", "ROL") &&
              SameCodes("مبلغ (لئو رومانی)", "RON") &&
              SameCodes("مبلغ (لئو)", "LEU") &&
              SameCodes("مبلغ (لئو قدیم و لئو رومانی)",
                  "ROL", "RON") &&
              SameCodes("مبلغ (لئو قدیم و لئو)",
                  "ROL", "LEU"),
            "db0407d26: ROL old leu, not RON",
            Codes("مبلغ (لئو قدیم رومانی)"));
        // BGL (old Bulgarian lev, 1000:1) read as BGN.
        Check(SameCodes("مبلغ (لف قدیم)", "BGL") &&
              SameCodes("مبلغ (لف قدیم بلغاریا)", "BGL") &&
              SameCodes("Amount (old Bulgarian lev)", "BGL") &&
              SameCodes("Amount (old lev)", "BGL") &&
              SameCodes("مبلغ (BGL)", "BGL") &&
              SameCodes("مبلغ (لف)", "BGN") &&
              SameCodes("مبلغ (لف قدیم و لف)",
                  "BGL", "BGN"),
            "db0407d26: BGL old lev, not BGN",
            Codes("مبلغ (لف قدیم)"));
    }

    private static void CanonicalLegacy()
    {
        Check(Canon("مارکا فنلند") == "cur:FIM" &&
              Canon("مارکای فنلندی") == "cur:FIM" &&
              Canon("finnish markka") == "cur:FIM" &&
              Canon("markka") == "cur:FIM" &&
              Canon("fim") == "cur:FIM" &&
              Canon("مارکا") == null &&
              Canon("پوند ایرلند") == "cur:IEP" &&
              Canon("پوند ایرلندی") == "cur:IEP" &&
              Canon("پونت ایرلند") == "cur:IEP" &&
              Canon("irish pound") == "cur:IEP" &&
              Canon("irish punt") == "cur:IEP" &&
              Canon("iep") == "cur:IEP" &&
              Canon("پونت") == null &&
              Canon("punt") == null &&
              Canon("فرانک لوکزامبورگ") == "cur:LUF" &&
              Canon("فرانک لوکزامبورگی") == "cur:LUF" &&
              Canon("luxembourg franc") == "cur:LUF" &&
              Canon("luf") == "cur:LUF" &&
              Canon("لیره مالت") == "cur:MTL" &&
              Canon("لیره مالتی") == "cur:MTL" &&
              Canon("maltese lira") == "cur:MTL" &&
              Canon("mtl") == "cur:MTL" &&
              Canon("پوند قبرس") == "cur:CYP" &&
              Canon("پوند قبرسی") == "cur:CYP" &&
              Canon("cyprus pound") == "cur:CYP" &&
              Canon("cypriot pound") == "cur:CYP" &&
              Canon("cyp") == "cur:CYP",
            "db0407d26: FIM/IEP/LUF/MTL/CYP canonical",
            string.Join(",", new[]
            {
                Canon("مارکا فنلند"), Canon("پوند ایرلند"),
                Canon("فرانک لوکزامبورگ"), Canon("پوند قبرس")
            }));
        Check(Canon("تولار اسلوونی") == "cur:SIT" &&
              Canon("تولار") == "cur:SIT" &&
              Canon("slovenian tolar") == "cur:SIT" &&
              Canon("tolar") == "cur:SIT" &&
              Canon("sit") == "cur:SIT" &&
              Canon("کرون اسلواکی") == "cur:SKK" &&
              Canon("slovak koruna") == "cur:SKK" &&
              Canon("skk") == "cur:SKK" &&
              Canon("کرون استونی") == "cur:EEK" &&
              Canon("کرون استونیایی") == "cur:EEK" &&
              Canon("estonian kroon") == "cur:EEK" &&
              Canon("kroon") == "cur:EEK" &&
              Canon("eek") == "cur:EEK" &&
              Canon("لاتس لتونی") == "cur:LVL" &&
              Canon("لاتس") == "cur:LVL" &&
              Canon("latvian lats") == "cur:LVL" &&
              Canon("lats") == "cur:LVL" &&
              Canon("lvl") == "cur:LVL" &&
              Canon("لیتاس لیتوانی") == "cur:LTL" &&
              Canon("لیتاس") == "cur:LTL" &&
              Canon("lithuanian litas") == "cur:LTL" &&
              Canon("litas") == "cur:LTL" &&
              Canon("ltl") == "cur:LTL" &&
              Canon("روبل شوروی") == "cur:SUR" &&
              Canon("soviet ruble") == "cur:SUR" &&
              Canon("sur") == "cur:SUR" &&
              Canon("کرون چکسلواکی") == "cur:CSK" &&
              Canon("czechoslovak koruna") == "cur:CSK" &&
              Canon("csk") == "cur:CSK" &&
              Canon("لئو قدیم") == "cur:ROL" &&
              Canon("لئو قدیم رومانی") == "cur:ROL" &&
              Canon("old romanian leu") == "cur:ROL" &&
              Canon("old leu") == "cur:ROL" &&
              Canon("rol") == "cur:ROL" &&
              Canon("لف قدیم") == "cur:BGL" &&
              Canon("لف قدیم بلغاریا") == "cur:BGL" &&
              Canon("old bulgarian lev") == "cur:BGL" &&
              Canon("old lev") == "cur:BGL" &&
              Canon("bgl") == "cur:BGL",
            "db0407d26: SIT..BGL canonical labels",
            string.Join(",", new[]
            {
                Canon("تولار اسلوونی"), Canon("کرون اسلواکی"),
                Canon("روبل شوروی"), Canon("لف قدیم")
            }));
    }

    private static void ChoiceAndDecimals()
    {
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "پوند", "پوند ایرلند")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "فرانک", "فرانک لوکزامبورگ")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "روبل", "روبل شوروی")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "لئو رومانی", "لئو قدیم")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "لف", "لف قدیم")) != null &&
              AccountingSemantics.IsCurrencyChoice("fim") &&
              AccountingSemantics.IsCurrencyChoice("iep") &&
              AccountingSemantics.IsCurrencyChoice("luf") &&
              AccountingSemantics.IsCurrencyChoice("mtl") &&
              AccountingSemantics.IsCurrencyChoice("cyp") &&
              AccountingSemantics.IsCurrencyChoice("sit") &&
              AccountingSemantics.IsCurrencyChoice("skk") &&
              AccountingSemantics.IsCurrencyChoice("eek") &&
              AccountingSemantics.IsCurrencyChoice("lvl") &&
              AccountingSemantics.IsCurrencyChoice("ltl") &&
              AccountingSemantics.IsCurrencyChoice("sur") &&
              AccountingSemantics.IsCurrencyChoice("csk") &&
              AccountingSemantics.IsCurrencyChoice("rol") &&
              AccountingSemantics.IsCurrencyChoice("bgl") &&
              AccountingSemantics.IsCurrencyChoice(
                  "slovak koruna") &&
              AccountingSemantics.IsCurrencyChoice("تولار"),
            "db0407d26: legacy choice splits");
        // Whole-unit exponents: LUF/ROL/BGL; the rest
        // keep their cents/pence/kopecks.
        Check(Decimals("(فرانک لوکزامبورگ)") == 0 &&
              Decimals("(لئو قدیم)") == 0 &&
              Decimals("(لف قدیم)") == 0 &&
              Decimals("(مارکا فنلند)") == 2 &&
              Decimals("(پوند ایرلند)") == 2 &&
              Decimals("(لیره مالت)") == 2 &&
              Decimals("(پوند قبرس)") == 2 &&
              Decimals("(تولار اسلوونی)") == 2 &&
              Decimals("(کرون اسلواکی)") == 2 &&
              Decimals("(کرون استونی)") == 2 &&
              Decimals("(لاتس لتونی)") == 2 &&
              Decimals("(لیتاس لیتوانی)") == 2 &&
              Decimals("(روبل شوروی)") == 2 &&
              Decimals("(کرون چکسلواکی)") == 2 &&
              AccountingSemantics.IsWholeUnitCurrency("LUF") &&
              AccountingSemantics.IsWholeUnitCurrency("ROL") &&
              AccountingSemantics.IsWholeUnitCurrency("BGL"),
            "db0407d26: legacy decimals by exponent",
            Convert.ToString(Decimals("(فرانک لوکزامبورگ)")) +
            "/" + Convert.ToString(Decimals("(مارکا فنلند)")));
    }

    private static void FaAdjectiveCanonical()
    {
        // More Dari adjective forms canonicalised to
        // nothing; نیپالی/مقدونیایی stems also broke the
        // label qualifiers (نپال/مقدونیه never match).
        Check(Canon("روپیه نیپالی") == "cur:NPR" &&
              Canon("فرانک جیبوتیایی") == "cur:DJF" &&
              Canon("لئو مولداویایی") == "cur:MDL" &&
              Canon("دینار مقدونیایی") == "cur:MKD" &&
              Canon("مارک بوسنیایی") == "cur:BAM" &&
              Canon("کواچا زامبیایی") == "cur:ZMW" &&
              Canon("کواچا مالاویایی") == "cur:MWK" &&
              Canon("سدی غنایی") == "cur:GHS" &&
              Canon("بیر اتیوپیایی") == "cur:ETB" &&
              Canon("پولا بوتسوانایی") == "cur:BWP" &&
              Canon("اسکودو کیپ وردی") == "cur:CVE" &&
              Canon("پوند جبل الطارقی") == "cur:GIP" &&
              Canon("کولون السالوادوری") == "cur:SVC" &&
              Canon("شیکل اسرائیلی") == "cur:ILS" &&
              Canon("کینا پاپوآیی") == "cur:PGK" &&
              Canon("لیون سیرالیونی") == "cur:SLE",
            "db0407d26: fa adjective canonical batch",
            string.Join(",", new[]
            {
                Canon("روپیه نیپالی"), Canon("دینار مقدونیایی"),
                Canon("مارک بوسنیایی"), Canon("سدی غنایی")
            }));
        Check(SameCodes("مبلغ (روپیه نیپالی)", "NPR") &&
              SameCodes("مبلغ (روپیه نیپالی و روپیه)",
                  "NPR", "PKR") &&
              SameCodes("مبلغ (دینار مقدونیایی)", "MKD") &&
              SameCodes("مبلغ (دینار مقدونیایی و دینار)",
                  "MKD", "DINAR") &&
              SameCodes("مبلغ (دینار مقدونیه)", "MKD"),
            "db0407d26: fa adjective labels نیپالی/مقدونیایی",
            Codes("مبلغ (روپیه نیپالی)") + "/" +
            Codes("مبلغ (دینار مقدونیایی)"));
    }

    private static void StatusForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال",
                "منفصل", "ترکیده", "نم‌زده", "بوگرفته",
                "له‌شده", "خردشده", "ریخته‌شده",
                "burst", "crushed", "waterlogged", "musty",
                "shattered", "frayed", "burnt-out",
                "burned-out"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db0407d26: excluded-status burst/damp forms",
            string.Join(",", field.Choices.Skip(1)
                .Where(c => !excluded.Contains(c))));
        // Traps stay counted: overdue rows still owe,
        // dented/bent/wrinkled goods still sell.
        var traps = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "معوق", "فرورفته", "خم‌شده", "چروک",
                "overdue", "dented", "bent", "wrinkled"
            }
        };
        var trapExcluded =
            AccountingSemantics.ExcludedValuesFor(traps);
        Check(trapExcluded.Length == 0,
            "db0407d26: status traps stay counted",
            string.Join(",", trapExcluded));
    }

    private static string Source(params string[] parts)
    {
        string cwd = System.IO.Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = System.IO.Path.Combine(path, part);
            if (System.IO.File.Exists(path))
                return System.IO.File.ReadAllText(path);
            cwd = System.IO.Directory.GetParent(cwd) == null
                ? null : System.IO.Directory.GetParent(cwd).FullName;
        }
        return "";
    }

    private static void TemplateOptions()
    {
        // Known-option check was case-insensitive but
        // every lookup exact: {"Name":"report"} passed
        // the check and the name was silently dropped;
        // {"title":...,"paragraphs":[...]} silently
        // dropped the title (same for slides). Source-
        // checked: OfficePlaybooks needs Excel interop
        // via ExcelTableBuilder, like prior lanes.
        string src = Source("src", "OMNIX.Core", "Agent",
            "OfficePlaybooks.cs");
        Check(src.Contains("NormalizeOptionKeys") &&
              src.Contains("duplicate template option"),
            "db0407d26: template option keys normalised");
        Check(src.Contains(
                  "title would be ignored with paragraphs") &&
              src.Contains(
                  "title would be ignored with slides"),
            "db0407d26: template title conflict named");
    }

    private static string SpecJson(string capacity, string metrics)
    {
        return "{\"title\":\"آزمایش\",\"language\":\"fa\"," +
            "\"capacity\":" + capacity + "," +
            "\"entities\":[{\"key\":\"items\"," +
            "\"sheet\":\"اجناس\",\"title\":\"اجناس\"," +
            "\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\"," +
            "\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"name\":\"الف\",\"amount\":100}]}]," +
            "\"summary\":{\"metrics\":[" + metrics + "]}}";
    }

    private static void SpecValidation()
    {
        // Arabic-keyboard / ZWNJ spellings of one label
        // are one indistinguishable header/row/sheet:
        // مجموع کلی beside مجموع كلي, مجموع‌کل beside
        // مجموع کل, كابل beside کابل all passed.
        List<string> errors;
        var metricDup = DatabaseSpecParser.Parse(SpecJson("200",
            "{\"label\":\"مجموع کلی\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}," +
            "{\"label\":\"مجموع كلي\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}"), out errors);
        bool metricRefused = metricDup == null &&
            errors.Any(e => e.Contains("duplicate"));
        var zwnjDup = DatabaseSpecParser.Parse(SpecJson("200",
            "{\"label\":\"مجموع‌کل\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}," +
            "{\"label\":\"مجموع کل\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}"), out errors);
        bool zwnjRefused = zwnjDup == null &&
            errors.Any(e => e.Contains("duplicate"));
        Check(metricRefused && zwnjRefused,
            "db0407d26: folded duplicate metric label refused",
            string.Join("; ", errors));
        string fieldDupJson =
            "{\"title\":\"آزمایش\",\"language\":\"fa\"," +
            "\"entities\":[{\"key\":\"items\"," +
            "\"sheet\":\"اجناس\",\"title\":\"اجناس\"," +
            "\"fields\":[" +
            "{\"key\":\"a\",\"label\":\"مبلغ کلی\"," +
            "\"type\":\"money\"}," +
            "{\"key\":\"b\",\"label\":\"مبلغ كلي\"," +
            "\"type\":\"money\"}],\"rows\":[]}]}";
        var fieldDup = DatabaseSpecParser.Parse(fieldDupJson,
            out errors);
        Check(fieldDup == null &&
              errors.Any(e => e.Contains("duplicate label")),
            "db0407d26: folded duplicate field label refused",
            string.Join("; ", errors));
        string sheetDupJson =
            "{\"title\":\"آزمایش\",\"language\":\"fa\"," +
            "\"entities\":[" +
            "{\"key\":\"a\",\"sheet\":\"كابل\"," +
            "\"title\":\"الف\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\"," +
            "\"type\":\"text\"}],\"rows\":[]}," +
            "{\"key\":\"b\",\"sheet\":\"کابل\"," +
            "\"title\":\"ب\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\"," +
            "\"type\":\"text\"}],\"rows\":[]}]}";
        var sheetDup = DatabaseSpecParser.Parse(sheetDupJson,
            out errors);
        Check(sheetDup == null &&
              errors.Any(e => e.Contains("duplicate sheet")),
            "db0407d26: folded duplicate sheet refused",
            string.Join("; ", errors));
        // AllowThousands read "2,00"/"20,0" as 200 and
        // Float read "2e2" as 200: a decimal-comma or
        // exponent capacity is not the integer sent.
        // Plain, fa-digit, +sign and .0 forms stay legal;
        // a real thousands group still parses (bounds
        // error names 1000, not an integer error).
        bool commaRefused = true, exponentRefused = true;
        foreach (string bad in new[] { "\"2,00\"", "\"20,0\"" })
        {
            var spec = DatabaseSpecParser.Parse(
                SpecJson(bad, ""), out errors);
            commaRefused = commaRefused && spec == null &&
                errors.Any(e => e.Contains("capacity"));
        }
        var exp = DatabaseSpecParser.Parse(
            SpecJson("\"2e2\"", ""), out errors);
        exponentRefused = exp == null &&
            errors.Any(e => e.Contains("capacity"));
        bool legal = true;
        foreach (string good in new[]
                 { "\"200\"", "\"۲۰۰\"", "\"+200\"",
                   "\"200.0\"", "200" })
        {
            var spec = DatabaseSpecParser.Parse(
                SpecJson(good, ""), out errors);
            legal = legal && spec != null;
        }
        var thousands = DatabaseSpecParser.Parse(
            SpecJson("\"1,000\"", ""), out errors);
        bool thousandsParsed = thousands == null &&
            errors.Any(e => e.Contains("1000"));
        Check(commaRefused && exponentRefused && legal &&
              thousandsParsed,
            "db0407d26: capacity comma/exponent bounds",
            string.Join("; ", errors));
    }
}
