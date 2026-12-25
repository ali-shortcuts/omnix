using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 4b7b70a, cycle
// 2026-12-24 13:07 Kabul). COM-bound fixes are source contracts,
// as in previous shards. In final the table-plan validator
// lives in ExcelPureLogic.cs, so the null-cell contract is
// checked there.
internal static class BughuntDb1307Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static string Src(string path)
    { return File.ReadAllText(path); }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDb1307Tests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null)
                throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        TemplateNullOverrides();
        WordCitationNullArgs();
        TableBuilderNullCells();
    }

    private static void TemplateNullOverrides()
    {
        // {"title":null,"sampleData":null,"capacity":null} were
        // DeepCloned over the template, wiping its title/defaults:
        // JSON null means "not supplied", as organization already
        // read it in the same method.
        List<string> errors;
        var baseline = DatabaseTemplates.Load("fuel_station",
            new JObject(), out errors, TemplateReader);
        Check(baseline != null, "bughunt-db1307: template baseline",
            string.Join("; ", errors));
        if (baseline == null) return;
        var spec = DatabaseTemplates.Load("fuel_station",
            JObject.Parse("{\"title\":null,\"sampleData\":null," +
                          "\"capacity\":null,\"organization\":null}"),
            out errors, TemplateReader);
        Check(spec != null, "bughunt-db1307: template null overrides load",
            string.Join("; ", errors));
        if (spec == null) return;
        Check(spec.Title == baseline.Title && spec.Title.Length > 0,
            "bughunt-db1307: title:null keeps template title",
            "<" + spec.Title + "> vs <" + baseline.Title + ">");
        Check(spec.SampleData == baseline.SampleData &&
              spec.Capacity == baseline.Capacity,
            "bughunt-db1307: sampleData/capacity null keep defaults");
    }

    private static void WordCitationNullArgs()
    {
        // {"paragraph":null} suppressed the Word source chip: the
        // JValue null is not C# null, so the story/start fallback
        // never ran. Same for {"start":null} dropping the range.
        var chips = ReadOnlyCitations.Derive("Word",
            "{\"paragraph\":null,\"story\":\"main\",\"start\":null}");
        Check(chips.Count == 1,
            "bughunt-db1307: word citation survives JSON null args",
            "count=" + chips.Count);
        var ranged = ReadOnlyCitations.Derive("Word",
            "{\"paragraph\":null,\"start\":10,\"count\":50}");
        Check(ranged.Count == 1 &&
              ranged[0].Sheet.Contains("chars 10-60"),
            "bughunt-db1307: word citation range with null paragraph",
            ranged.Count > 0 ? ranged[0].Sheet : "none");
    }

    private static void TableBuilderNullCells()
    {
        // {"formula":null,"date":"2026-01-01"} was rejected as
        // both-supplied, and {"sheet":null} said "must be a JSON
        // string" while uniqueName/design/title read null as
        // not supplied. COM-bound file: source contract.
        string builder = Src("src/OMNIX.Core/Tools/ExcelPureLogic.cs");
        Check(builder.Contains(
                  "obj[\"formula\"].Type != JTokenType.Null") &&
              builder.Contains(
                  "obj[\"date\"].Type != JTokenType.Null") &&
              builder.Contains(
                  "plan[\"sheet\"].Type != JTokenType.Null"),
            "bughunt-db1307: table builder JSON null means absent");
    }
}
