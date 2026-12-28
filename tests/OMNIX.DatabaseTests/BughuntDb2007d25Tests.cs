using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;

// db2007d25 (2026-12-25 20:07 Kabul, database/Word/PPT lane):
// backlog — Latin-American qualifiers CUP/DOP/UYU collapsed
// into generic PESO, GTQ/PEN/BOB/PYG/CRC/PAB/HNL/NIO/HTG/AWG
// named none (PYG is whole-unit, ISO exponent 0); excluded
// status noun forms (revocation/foreclosure/محرومیت…)
// entered totals; deck early step budget counted slides
// only, so notes steps were built before the refusal.
// COM unprovable here.
internal static class BughuntDb2007d25Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        PesoBacklog();
        UniqueNameBacklog();
        CanonicalAndDecimals();
        StatusNounForms();
        NotesStepFloor();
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

    private static void PesoBacklog()
    {
        Check(SameCodes("مبلغ (پزو کوبا)", "CUP") &&
              SameCodes("Amount (Cuban peso)", "CUP") &&
              SameCodes("مبلغ (CUP)", "CUP") &&
              SameCodes("مبلغ (پزو دومینیکن)", "DOP") &&
              SameCodes("Amount (Dominican peso)", "DOP") &&
              SameCodes("مبلغ (DOP)", "DOP") &&
              SameCodes("مبلغ (پزو اروگوئه)", "UYU") &&
              SameCodes("Amount (Uruguayan peso)", "UYU") &&
              SameCodes("مبلغ (UYU)", "UYU"),
            "db2007d25: CUP/DOP/UYU pesos",
            Codes("مبلغ (پزو کوبا)"));
        Check(SameCodes("مبلغ (پزو کوبا و پزو)", "CUP", "PESO") &&
              SameCodes("مبلغ (پزو)", "PESO") &&
              SameCodes("مبلغ (پزو کوبا و پزو مکزیک)", "CUP", "MXN"),
            "db2007d25: mixed peso headings keep both",
            Codes("مبلغ (پزو کوبا و پزو)"));
    }

    private static void UniqueNameBacklog()
    {
        Check(SameCodes("مبلغ (کتزال گواتمالا)", "GTQ") &&
              SameCodes("Amount (Guatemalan quetzal)", "GTQ") &&
              SameCodes("مبلغ (GTQ)", "GTQ") &&
              SameCodes("مبلغ (سول پرو)", "PEN") &&
              SameCodes("Amount (Peruvian sol)", "PEN") &&
              SameCodes("مبلغ (PEN)", "PEN") &&
              SameCodes("مبلغ (بولیویانو)", "BOB") &&
              SameCodes("Amount (Bolivian boliviano)", "BOB") &&
              SameCodes("مبلغ (BOB)", "BOB") &&
              SameCodes("مبلغ (گوارانی پاراگوئه)", "PYG") &&
              SameCodes("Amount (Paraguayan guarani)", "PYG") &&
              SameCodes("مبلغ (PYG)", "PYG"),
            "db2007d25: GTQ/PEN/BOB/PYG",
            Codes("مبلغ (سول پرو)"));
        Check(SameCodes("مبلغ (کولون کاستاریکا)", "CRC") &&
              SameCodes("Amount (Costa Rican colon)", "CRC") &&
              SameCodes("Amount (Costa Rican colón)", "CRC") &&
              SameCodes("مبلغ (CRC)", "CRC") &&
              SameCodes("مبلغ (بالبوآ پاناما)", "PAB") &&
              SameCodes("Amount (Panamanian balboa)", "PAB") &&
              SameCodes("مبلغ (PAB)", "PAB") &&
              SameCodes("مبلغ (لمپیرا هندوراس)", "HNL") &&
              SameCodes("Amount (Honduran lempira)", "HNL") &&
              SameCodes("مبلغ (HNL)", "HNL") &&
              SameCodes("مبلغ (کوردوبا نیکاراگوئه)", "NIO") &&
              SameCodes("Amount (Nicaraguan cordoba)", "NIO") &&
              SameCodes("مبلغ (NIO)", "NIO"),
            "db2007d25: CRC/PAB/HNL/NIO",
            Codes("مبلغ (کولون کاستاریکا)"));
        // Bare سول/کولون/فلورین/کوردوبا are not currencies
        // (sun/colon-anatomy/historical florin/city traps).
        Check(SameCodes("مبلغ (گورد هائیتی)", "HTG") &&
              SameCodes("Amount (Haitian gourde)", "HTG") &&
              SameCodes("مبلغ (HTG)", "HTG") &&
              SameCodes("مبلغ (فلورین آروبا)", "AWG") &&
              SameCodes("Amount (Aruban florin)", "AWG") &&
              SameCodes("مبلغ (AWG)", "AWG") &&
              SameCodes("مبلغ (سول)") &&
              SameCodes("مبلغ (کولون)") &&
              SameCodes("مبلغ (فلورین)") &&
              SameCodes("مبلغ (کوردوبا)") &&
              SameCodes("sol amount") &&
              SameCodes("colon amount"),
            "db2007d25: HTG/AWG, bare traps none",
            Codes("مبلغ (فلورین آروبا)"));
    }

    private static void CanonicalAndDecimals()
    {
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "پزو کوبا") == "cur:CUP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "cup") == "cur:CUP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پزو دومینیکن") == "cur:DOP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "dop") == "cur:DOP" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "پزو اروگوئه") == "cur:UYU" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "uyu") == "cur:UYU" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کتزال گواتمالا") == "cur:GTQ" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "gtq") == "cur:GTQ" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "سول پرو") == "cur:PEN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "pen") == "cur:PEN" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "سول") == null,
            "db2007d25: peso/GTQ/PEN canonical labels");
        Check(AccountingSemantics.CanonicalDimensionChoice(
                "بولیویانو") == "cur:BOB" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "bob") == "cur:BOB" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "گوارانی پاراگوئه") == "cur:PYG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "pyg") == "cur:PYG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کولون کاستاریکا") == "cur:CRC" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "crc") == "cur:CRC" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "بالبوآ پاناما") == "cur:PAB" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "pab") == "cur:PAB" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "لمپیرا هندوراس") == "cur:HNL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "hnl") == "cur:HNL" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "کوردوبا نیکاراگوئه") == "cur:NIO" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "nio") == "cur:NIO" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "گورد هائیتی") == "cur:HTG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "htg") == "cur:HTG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "فلورین آروبا") == "cur:AWG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "awg") == "cur:AWG" &&
              AccountingSemantics.CanonicalDimensionChoice(
                "فلورین") == null,
            "db2007d25: BOB..AWG canonical labels");
        Check(AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "پزو کوبا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "کتزال گواتمالا")) != null &&
              AccountingSemantics.CurrencyField(ChoiceEntity(
                "افغانی", "فلورین آروبا")) != null &&
              AccountingSemantics.IsCurrencyChoice("cup") &&
              AccountingSemantics.IsCurrencyChoice("gtq") &&
              AccountingSemantics.IsCurrencyChoice("pyg") &&
              AccountingSemantics.IsCurrencyChoice("awg"),
            "db2007d25: backlog choice splits");
        // PYG minor unit is 0; the rest keep cents.
        Check(Decimals("(پزو کوبا)") == 2 &&
              Decimals("(پزو اروگوئه)") == 2 &&
              Decimals("(کتزال گواتمالا)") == 2 &&
              Decimals("(سول پرو)") == 2 &&
              Decimals("(بولیویانو)") == 2 &&
              Decimals("(گوارانی پاراگوئه)") == 0 &&
              Decimals("(کولون کاستاریکا)") == 2 &&
              Decimals("(بالبوآ پاناما)") == 2 &&
              Decimals("(لمپیرا هندوراس)") == 2 &&
              Decimals("(کوردوبا نیکاراگوئه)") == 2 &&
              Decimals("(گورد هائیتی)") == 2 &&
              Decimals("(فلورین آروبا)") == 2 &&
              AccountingSemantics.IsWholeUnitCurrency("PYG"),
            "db2007d25: backlog cents, PYG whole-unit",
            Convert.ToString(Decimals("(گوارانی پاراگوئه)")));
    }

    private static void StatusNounForms()
    {
        var field = new DbField
        {
            Key = "status", Label = "حالت", Type = "choice",
            Choices = new List<string>
            {
                "فعال", "محرومیت", "ممنوعیت", "ورشکستگی",
                "انحلال", "بازنشستگی", "برکناری",
                "revocation", "blacklisting", "delisting",
                "foreclosure", "repossession", "detention",
                "disposal", "duplication", "obsolescence",
                "deactivation", "discontinuation",
                "deprecation", "archiving", "charge-off",
                "in default"
            }
        };
        var excluded = AccountingSemantics.ExcludedValuesFor(field);
        Check(field.Choices.Skip(1)
                  .All(c => excluded.Contains(c)) &&
              !excluded.Contains("فعال"),
            "db2007d25: excluded-status noun forms",
            string.Join(",", excluded));
    }

    private static string ThrowsMessage(Action action)
    {
        try { action(); return null; }
        catch (ArgumentException ex) { return ex.Message; }
    }

    private static void NotesStepFloor()
    {
        // 121 slides with notes = 242 steps (240 compiled
        // bound since db0107d26): refused by the early
        // floor before a late malformed slide's error.
        var slides = new JArray();
        for (int i = 0; i < 121; i++)
            slides.Add(new JObject
                { ["title"] = "s" + i, ["notes"] = "n" + i });
        slides[18] = "not-an-object";
        string msg = ThrowsMessage(() =>
            DocumentCompiler.CompileDeck(slides, 1));
        Check(msg != null && msg.Contains("Split"),
            "db2007d25: deck notes floor refused early", msg);

        // Case-variant Notes key also adds a step.
        var caseSlides = new JArray();
        for (int i = 0; i < 121; i++)
            caseSlides.Add(new JObject
                { ["title"] = "s" + i, ["Notes"] = "n" + i });
        caseSlides[18] = "not-an-object";
        msg = ThrowsMessage(() =>
            DocumentCompiler.CompileDeck(caseSlides, 1));
        Check(msg != null && msg.Contains("Split"),
            "db2007d25: deck Notes-key floor refused early", msg);

        // At budget still compiles: 18 slides + notes = 36
        // steps; whitespace-only notes add no step (36 slides).
        var ok = new JArray();
        for (int i = 0; i < 18; i++)
            ok.Add(new JObject
                { ["title"] = "s" + i, ["notes"] = "n" + i });
        Check(DocumentCompiler.CompileDeck(ok, 1).Count == 36,
            "db2007d25: 18 noted slides still compile");
        var blankNotes = new JArray();
        for (int i = 0; i < 36; i++)
            blankNotes.Add(new JObject
                { ["title"] = "s" + i, ["notes"] = "   " });
        Check(DocumentCompiler.CompileDeck(
                blankNotes, 1).Count == 36,
            "db2007d25: whitespace notes add no step");
    }
}
