using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base f3f7956, cycle
// 2026-12-24 14:07 Kabul). COM-bound fixes are source contracts,
// as in previous shards.
internal static class BughuntDb1407Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        AggregateAlsoBlank();
        TemplateOrganization();
        LetterBlankLines();
        NotesWhitespace();
        TableSheetName();
    }

    private static void AggregateAlsoBlank()
    {
        // Stock matched on name+unit: with the unit cell blank the
        // formula's SUMIFS criteria was a blank reference (Excel
        // reads it as 0, matching blank/zero-unit movements) while
        // the evaluator counted no movements and reported the base
        // as the expected value. Composite lookup pulls already
        // blank on either key; aggregate stock must do the same,
        // in formula and mirror alike.
        List<string> errors;
        var spec = DatabaseTemplates.Load("grocery", new JObject(),
            out errors);
        Check(spec != null, "bughunt-db1407: grocery loads",
            string.Join("; ", errors));
        if (spec == null) return;
        var goods = spec.Entity("goods");
        var stock = goods.Field("stock");
        var sample = (JObject)goods.Rows[0].DeepClone();
        double value;
        Check(DatabaseCompiler.TryEvaluateFormula(spec, goods, stock,
                  sample, out value),
            "bughunt-db1407: stock evaluates with unit present");
        var blankUnit = (JObject)sample.DeepClone();
        blankUnit.Remove("unit");
        Check(!DatabaseCompiler.TryEvaluateFormula(spec, goods, stock,
                  blankUnit, out value),
            "bughunt-db1407: stock mirror blanks without unit");
        var emptyUnit = (JObject)sample.DeepClone();
        emptyUnit["unit"] = "  ";
        Check(!DatabaseCompiler.TryEvaluateFormula(spec, goods, stock,
                  emptyUnit, out value),
            "bughunt-db1407: stock mirror blanks on whitespace unit");
        // Compiled stock formula guards the unit column (D) too,
        // not only the name column (B).
        var plan = DatabaseCompiler.Compile(spec);
        var stockFormulas = plan.Stages
            .SelectMany(s => s.Args.Descendants().OfType<JValue>())
            .Where(v => v.Type == JTokenType.String &&
                        v.Value is string)
            .Select(v => (string)v.Value)
            .Where(f => f.Contains("SUMIFS") &&
                        f.Contains("SUMPRODUCT"))
            .ToList();
        Check(stockFormulas.Count > 0 &&
              stockFormulas.All(f => f.Contains("$D5=\"\"")),
            "bughunt-db1407: stock formula guards blank unit cell",
            stockFormulas.FirstOrDefault());
    }

    private static void TemplateOrganization()
    {
        // organization was checked only for length/control chars:
        // a bidi override or lone surrogate passed here and failed
        // later as a "title" error the model could not act on, and
        // an organization literally containing {organization}
        // left the placeholder visible in the built title.
        List<string> errors;
        var spec = DatabaseTemplates.Load("grocery",
            new JObject { ["organization"] = "دکان \u202Eevil" },
            out errors);
        Check(spec == null && errors.Any(
                  e => e.Contains("organization")),
            "bughunt-db1407: bidi organization named in error",
            string.Join("; ", errors));
        spec = DatabaseTemplates.Load("grocery",
            new JObject { ["organization"] = "{organization}" },
            out errors);
        Check(spec == null && errors.Any(
                  e => e.Contains("organization")),
            "bughunt-db1407: placeholder organization rejected",
            string.Join("; ", errors));
        spec = DatabaseTemplates.Load("grocery",
            new JObject { ["organization"] = "دکان نور" },
            out errors);
        Check(spec != null && spec.Title.Contains("دکان نور") &&
              !spec.Title.Contains("{organization}"),
            "bughunt-db1407: ordinary organization still substituted",
            string.Join("; ", errors));
        // Blank organization: interior double spaces left by the
        // removed placeholder collapse fully, not by one pass.
        spec = DatabaseTemplates.Load("grocery",
            new JObject { ["title"] = "گزارش  {organization}  سالانه" },
            out errors);
        Check(spec != null && spec.Title == "گزارش سالانه",
            "bughunt-db1407: blank organization collapses spaces",
            spec == null ? string.Join("; ", errors) : spec.Title);
    }

    private static void LetterBlankLines()
    {
        // Body blank lines are the author's paragraph spacing:
        // "para1\n\npara2" dropped the blank paragraph, gluing the
        // letter's sections together. Interior blanks stay;
        // leading/trailing blanks still trim.
        var plan = WordLane.PlanLetter(new JObject
        {
            ["subject"] = "موضوع",
            ["body"] = "\nپاراگراف اول\n\n\nپاراگراف دوم\n"
        });
        var texts = plan.Paragraphs.Select(p => p.Text).ToList();
        int first = texts.IndexOf("پاراگراف اول");
        Check(first >= 0 && first + 3 < texts.Count &&
              texts[first + 1] == "" && texts[first + 2] == "" &&
              texts[first + 3] == "پاراگراف دوم",
            "bughunt-db1407: letter keeps interior blank lines",
            string.Join("|", texts));
        Check(plan.JoinedText.Contains(
                  "پاراگراف اول\r\r\rپاراگراف دوم"),
            "bughunt-db1407: joined letter text keeps blank paragraphs");
        var single = WordLane.PlanLetter(new JObject
        {
            ["subject"] = "موضوع", ["body"] = "تنها پاراگراف"
        });
        Check(single.Paragraphs.Count(p => p.Text == "") == 0,
            "bughunt-db1407: single-paragraph letter unchanged");
    }

    private static void NotesWhitespace()
    {
        // notes.append accepted a whitespace-only addition: the
        // preview promised an append, apply added blank lines and
        // a journal entry for a no-op. Empty already threw.
        Check(Throws(() =>
                  PowerPointFidelity.AppendNotesText("old", "   ")),
            "bughunt-db1407: whitespace-only notes append refused");
        Check(Throws(() =>
                  PowerPointFidelity.AppendNotesText("old", "\n\n")),
            "bughunt-db1407: blank-lines notes append refused");
        Check(PowerPointFidelity.AppendNotesText("old", "یادداشت") ==
              "old\nیادداشت",
            "bughunt-db1407: ordinary notes append unchanged");
        // The describe/preview validation names the same rule, so
        // preview cannot promise what apply then refuses.
        string ppt = File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        // db1607 strengthened whitespace-only to invisible-only.
        Check(ppt.Contains("HasVisibleText(text)"),
            "bughunt-db1407: notes preview refuses whitespace text");
    }

    private static void TableSheetName()
    {
        // create_data_table sheet names: bidi overrides and lone
        // surrogates passed validation (format chars are not
        // control chars), spoofing the sheet tab / breaking COM;
        // the unique-name truncation could split a surrogate pair.
        // Provenance (DB4): plan validation split out of the
        // COM-bound ExcelTableBuilder into the pure
        // ExcelTablePlanValidator (ExcelPureLogic.cs), whose
        // ValidateSheetName rejects bidi ranges and lone
        // surrogates directly — so assert behaviour, not the old
        // HasUnsafeText source pin in the builder file.
        Func<string, string> plan = sheet =>
            "{\"sheet\":\"" + sheet +
            "\",\"headers\":[\"نام\"],\"rows\":[[\"احمد\"]]}";
        Check(Throws(() => ExcelTablePlanValidator.ValidatePlan(
                  plan("فروش\\u202E"))),
            "bughunt-db1407: table sheet name rejects bidi/surrogates");
        // Literal lone surrogate in the JSON text (the \ud800
        // escape form is normalised to U+FFFD by the JSON reader
        // before validation ever sees it).
        Check(Throws(() => ExcelTablePlanValidator.ValidatePlan(
                  plan("فروش\uD800"))),
            "bughunt-db1407: table sheet name rejects lone surrogate");
        Check(!Throws(() => ExcelTablePlanValidator.ValidatePlan(
                  plan("فروش"))),
            "bughunt-db1407: plain Dari sheet name still legal");
        string builder = File.ReadAllText(
            "src/OMNIX.Core/Tools/ExcelTableBuilder.cs");
        Check(builder.Contains("IsHighSurrogate"),
            "bughunt-db1407: unique sheet truncation keeps pairs");
    }
}
