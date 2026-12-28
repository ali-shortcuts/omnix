using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;

// db0707d26 (2026-12-26 07:07 Kabul, database lane):
// backlog (1) typed inline choices: Excel parses an inline
// validation source itself, so "001"/"7/23"/"TRUE"/"10%"
// items are stored typed (1, a date, boolean, 0.1) and the
// exact text choice is lost; they must ride the lists sheet
// as text cells like comma/quote choices already do.
// backlog (2) CF formula length: no 255 cap is documented
// for conditional-formatting formulas (that cap is data
// validation); the formula cap is 8,192, but a string
// constant over 255 inside any formula is refused by Excel
// and passed ValidateExcelFormula. backlog (3) defined-name
// '?': Microsoft's current syntax allows only period and
// underscore after the first character (legacy Excel also
// took '?'/'\'); keep the fail-closed rule and pin it.
// Fresh: an autoFrom text pull is a computed formula cell
// wearing the "@" text format, which the table builder (and
// the db0637 compile guard mirroring it) refuses, so a legal
// spec died at compile/apply. Fresh: programmatic choice
// lists (null/empty/blank/
// duplicate/unsafe/'=' entries) compiled clean or crashed
// with NullReference instead of a repair hint, and duplicate
// create-table sheet names (entity/entity, entity/lists,
// summary/entity) died mid-build after earlier sheets.
internal static class BughuntDb0707d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        TypedInlineChoices();
        ConditionalFormulaLength();
        DefinedNameQuestionMark();
        ProgrammaticChoiceGuard();
        DuplicateSheetGuard();
        AutoFromTextFormulaCell();
    }

    private static DatabaseSpec ParseOk(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string ChoiceSpecJson(string[] choices)
    {
        var arr = new JArray(choices.Select(c => (JToken)c).ToArray());
        return "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"kind\",\"label\":\"Kind\"," +
            "\"type\":\"choice\",\"choices\":" + arr.ToString() + "}]}]}";
    }

    private static string ValidationSource(CompiledDatabasePlan plan)
    {
        var stage = plan.Stages.FirstOrDefault(s =>
            s.Id != null && s.Id.StartsWith("db-validate-"));
        if (stage == null) return null;
        var args = stage.Args["args"] as JObject;
        return args == null ? null : (string)args["source"];
    }

    private static void TypedInlineChoices()
    {
        string[][] typed =
        {
            new[] { "001", "002" },
            new[] { "7/23", "5/1" },
            new[] { "TRUE", "FALSE" },
            new[] { "10%", "20%" },
            new[] { "1E5", "2E5" },
            new[] { "2024-01-01", "2024-02-01" },
            new[] { "12:30", "13:45" },
            new[] { "JAN1", "FEB1" },
            new[] { "#N/A", "ok" },
            new[] { "'001", "'002" },
            new[] { "+5", "-5" },
            new[] { "1.5", "2.5" },
        };
        foreach (string[] choices in typed)
        {
            var spec = ParseOk(ChoiceSpecJson(choices),
                "db0707d26: typed-choice fixture parses " + choices[0]);
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            string source = ValidationSource(plan);
            var lists = plan.Stages.FirstOrDefault(s => s.Id == "db-lists");
            string listsText = lists == null ? "" :
                lists.Args.ToString();
            Check(source != null &&
                  source.StartsWith("=", StringComparison.Ordinal) &&
                  source.Contains("Lists") &&
                  lists != null &&
                  choices.All(c => listsText.Contains(
                      "\"" + c.Replace("\"", "\\\"") + "\"")),
                "db0707d26: typed choices ride lists sheet: " +
                    string.Join("/", choices),
                "source=" + source);
        }
        string[][] plain =
        {
            new[] { "Cash", "Card" },
            new[] { "A1", "B2" },
            new[] { "Q1", "Q2" },
            new[] { "12.5kg", "5kg" },
        };
        foreach (string[] choices in plain)
        {
            var spec = ParseOk(ChoiceSpecJson(choices),
                "db0707d26: plain-choice fixture parses " + choices[0]);
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            string source = ValidationSource(plan);
            Check(source == "\"" + string.Join(",", choices) + "\"" &&
                  plan.Stages.All(s => s.Id != "db-lists"),
                "db0707d26: plain choices stay inline: " +
                    string.Join("/", choices),
                "source=" + source);
        }
    }

    private static bool FeatureThrows(string formula)
    {
        try
        {
            ExcelCapabilityPlan.ValidateFeatureArgs(
                "conditional.formula", new JObject
                {
                    ["sheet"] = "Items", ["address"] = "A5:A9",
                    ["formula"] = formula, ["fillColor"] = "#FFF2CC"
                });
            return false;
        }
        catch (ArgumentException) { return true; }
    }

    private static void ConditionalFormulaLength()
    {
        // Over the 255 validation cap but a legal CF formula:
        // a long OR chain with no long string constant.
        string longCf = "=OR(" + string.Join(",",
            Enumerable.Range(1, 40).Select(i => "$A5=" + i)) + ")";
        Check(longCf.Length > 255 && !FeatureThrows(longCf),
            "db0707d26: CF formula over 255 stays legal",
            "len=" + longCf.Length);
        string hugeCf = "=OR(" + string.Join(",",
            Enumerable.Range(1, 2000).Select(i => "$A5=" + i)) + ")";
        Check(hugeCf.Length > 8192 && FeatureThrows(hugeCf),
            "db0707d26: CF formula over 8192 refused",
            "len=" + hugeCf.Length);
        // Excel refuses a string constant over 255 in any
        // formula, CF included; exactly 255 stays legal.
        string lit255 = "=$A5=\"" + new string('x', 255) + "\"";
        string lit256 = "=$A5=\"" + new string('x', 256) + "\"";
        Check(!FeatureThrows(lit255) && FeatureThrows(lit256),
            "db0707d26: CF string constant capped at 255");
        bool cellThrows = false;
        try { OfficeWriteSafety.ValidateExcelFormula(lit256); }
        catch (ArgumentException) { cellThrows = true; }
        Check(cellThrows,
            "db0707d26: cell formula string constant capped at 255");
        // Escaped quotes count once: 255 x + one literal quote.
        string escaped = "=$A5=\"" + new string('x', 254) + "\"\"\"";
        Check(!FeatureThrows(escaped),
            "db0707d26: escaped quote counts as one character");
    }

    private static void DefinedNameQuestionMark()
    {
        Check(!HostGuards.IsValidDefinedName("Sales?Tax") &&
              !HostGuards.IsValidDefinedName("?Sales") &&
              !HostGuards.IsValidDefinedName("Sales\\Tax"),
            "db0707d26: '?' and '\\' after first char refused (pinned)");
        Check(HostGuards.IsValidDefinedName("Sales.Tax") &&
              HostGuards.IsValidDefinedName("Sales_Tax") &&
              HostGuards.IsValidDefinedName("\\Sales"),
            "db0707d26: period/underscore/leading backslash legal");
    }

    private static bool CompileThrowsArgument(DatabaseSpec spec)
    {
        try { DatabaseCompiler.Compile(spec); return false; }
        catch (Exception ex) { return ex is ArgumentException; }
    }

    private static DatabaseSpec ChoiceSpec()
    {
        return ParseOk(ChoiceSpecJson(new[] { "a", "b" }),
            "db0707d26: guard fixture parses");
    }

    private static void ProgrammaticChoiceGuard()
    {
        var spec = ChoiceSpec();
        if (spec == null) return;
        var field = spec.Entities[0].Fields
            .First(f => f.Key == "kind");

        field.Choices = null;
        Check(CompileThrowsArgument(spec),
            "db0707d26: choice field without choices refused");
        field.Choices = new List<string>();
        Check(CompileThrowsArgument(spec),
            "db0707d26: empty choice list refused");
        field.Choices = new List<string> { null, "b" };
        Check(CompileThrowsArgument(spec),
            "db0707d26: null choice refused, not a crash");
        field.Choices = new List<string> { "", "b" };
        Check(CompileThrowsArgument(spec),
            "db0707d26: blank choice refused");
        field.Choices = new List<string> { "a", "A" };
        Check(CompileThrowsArgument(spec),
            "db0707d26: duplicate choices refused");
        field.Choices = new List<string> { "=SUM(A1)", "b" };
        Check(CompileThrowsArgument(spec),
            "db0707d26: formula-looking choice refused at compile");
        field.Choices = new List<string> { "\u202Eabc", "b" };
        Check(CompileThrowsArgument(spec),
            "db0707d26: bidi-override choice refused");
        field.Choices = new List<string> { "a", "b" };
        Check(!CompileThrowsArgument(spec),
            "db0707d26: clean programmatic choices still compile");
    }

    private static void DuplicateSheetGuard()
    {
        var spec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"one\",\"sheet\":\"One\",\"title\":\"One\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}]}," +
            "{\"key\":\"two\",\"sheet\":\"Two\",\"title\":\"Two\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}]}]}",
            "db0707d26: duplicate-sheet fixture parses");
        if (spec == null) return;
        spec.Entities[1].Sheet = "one";
        Check(CompileThrowsArgument(spec),
            "db0707d26: duplicate entity sheets refused at compile");
        spec.Entities[1].Sheet = "Two";
        Check(!CompileThrowsArgument(spec),
            "db0707d26: distinct sheets still compile");

        // Entity named Lists only collides when a lists sheet
        // is actually created (typed choices force one now).
        var listsSpec = ChoiceSpec();
        if (listsSpec == null) return;
        listsSpec.Entities[0].Sheet = "Lists";
        Check(!CompileThrowsArgument(listsSpec),
            "db0707d26: Lists entity with inline choices compiles");
        listsSpec.Entities[0].Fields
                .First(f => f.Key == "kind").Choices =
            new List<string> { "001", "002" };
        Check(CompileThrowsArgument(listsSpec),
            "db0707d26: Lists entity + lists sheet refused");

        var summarySpec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}]}]," +
            "\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
            "\"metrics\":[{\"label\":\"Count\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}]}}",
            "db0707d26: summary fixture parses");
        if (summarySpec == null) return;
        summarySpec.Summary.Sheet = "items";
        Check(CompileThrowsArgument(summarySpec),
            "db0707d26: summary/entity sheet collision refused");
    }

    private static void AutoFromTextFormulaCell()
    {
        var spec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"customers\",\"sheet\":\"Customers\"," +
            "\"title\":\"Customers\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"province\",\"label\":\"Province\"," +
            "\"type\":\"text\"}],\"rows\":[{\"name\":\"Ahmad\"," +
            "\"province\":\"Kabul\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\"," +
            "\"fields\":[{\"key\":\"customer\",\"label\":\"Customer\"," +
            "\"type\":\"lookup\",\"lookup\":{\"entity\":\"customers\"," +
            "\"field\":\"name\"}}," +
            "{\"key\":\"province\",\"label\":\"Province\"," +
            "\"type\":\"text\",\"autoFrom\":{\"entity\":\"customers\"," +
            "\"matchField\":\"name\",\"valueField\":\"province\"}}," +
            "{\"key\":\"amount\",\"label\":\"Amount\",\"type\":\"money\"}]," +
            "\"rows\":[{\"customer\":\"Ahmad\",\"amount\":100}]}]}",
            "db0707d26: autoFrom text fixture parses");
        if (spec == null) return;
        CompiledDatabasePlan plan = null;
        try { plan = DatabaseCompiler.Compile(spec); }
        catch (Exception ex)
        {
            Check(false, "db0707d26: autoFrom text spec compiles",
                ex.Message);
            return;
        }
        var create = plan.Stages.FirstOrDefault(
            s => s.Id == "db-create-sales");
        var rows = create == null ? null
            : create.Args["rows"] as JArray;
        bool formulaNoAt = rows != null && rows
            .SelectMany(r => ((JArray)r).OfType<JObject>())
            .Any(c => c["formula"] != null &&
                      (string)c["numberFormat"] != "@");
        bool anyFormulaAt = rows != null && rows
            .SelectMany(r => ((JArray)r).OfType<JObject>())
            .Any(c => c["formula"] != null &&
                      (string)c["numberFormat"] == "@");
        Check(formulaNoAt && !anyFormulaAt,
            "db0707d26: autoFrom formula cell carries no @ format");
    }
}
