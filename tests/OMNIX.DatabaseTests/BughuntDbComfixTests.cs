using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Database-lane bug-hunt regressions (base 238319c): empty-row computed
// columns had no formula seed for FillDown, summary counts could COUNTA a
// filled-down autoFrom text column, create_data_table stages could exceed
// ExcelTableBuilder bounds and die mid-build, non-string primitive/language
// crashed instead of returning repair hints, repeated stage-id shortening
// exceeded 40 chars, chained-formula evaluation choked on exponent form,
// and pre-1900 Gregorian dates passed validation.
internal static class BughuntDbComfixTests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDbComfixTests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        EmptyRowsSeed();
        SummaryCountColumn();
        CreateTableGuard();
        TypeCrashHints();
        StageIdBound();
        ExponentEvaluation();
        Pre1900Date();
    }

    private static void EmptyRowsSeed()
    {
        var spec = Parse(
            "{\"title\":\"Database\",\"language\":\"en\",\"sampleData\":false,\"entities\":[{" +
            "\"key\":\"students\",\"sheet\":\"Students\",\"title\":\"Students\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"fee\",\"label\":\"Fee (AFN)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"paid\",\"label\":\"Paid (AFN)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"balance\",\"label\":\"Balance (AFN)\",\"type\":\"formula\",\"formula\":\"{fee}-{paid}\",\"total\":true}]}]}",
            "bughunt-db: sampleData=false spec parses");
        if (spec != null)
        {
            var plan = DatabaseCompiler.Compile(spec);
            var seedStage = plan.Stages.FirstOrDefault(s =>
                s.Id.StartsWith("db-seed-students-"));
            string seedBalance = StageLookup.CellFormula(plan,
                "balance", "db-seed-");
            string seedId = StageLookup.CellFormula(plan, "id",
                "db-seed-");
            Check(seedStage != null &&
                  seedStage.Tool == "insert_formula" &&
                  seedBalance != null &&
                  seedBalance.Contains("COUNT("),
                "bughunt-db: empty entity seeds balance formula before fill-down",
                seedBalance ?? "no seed stage");
            Check(seedId != null && seedId.Contains("ROW()"),
                "bughunt-db: empty entity seeds id formula");
            int seedIndex = plan.Stages.IndexOf(seedStage);
            int fillIndex = plan.Stages.FindIndex(s =>
                s.Id.StartsWith("db-fill-students-"));
            Check(seedIndex >= 0 && fillIndex > seedIndex,
                "bughunt-db: seed stage runs before its fill-down stage");
        }

        // With sample rows the create stage already writes the formula
        // cell, so no seed stages may appear (stage-count stability).
        var withRows = Parse(
            "{\"title\":\"Database\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"students\",\"sheet\":\"Students\",\"title\":\"Students\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"fee\",\"label\":\"Fee (AFN)\",\"type\":\"money\"}," +
            "{\"key\":\"paid\",\"label\":\"Paid (AFN)\",\"type\":\"money\"}," +
            "{\"key\":\"balance\",\"label\":\"Balance (AFN)\",\"type\":\"formula\",\"formula\":\"{fee}-{paid}\"}]," +
            "\"rows\":[{\"name\":\"Ahmad (sample)\",\"fee\":100,\"paid\":40}]}]}",
            "bughunt-db: sample spec parses");
        if (withRows != null)
        {
            var plan = DatabaseCompiler.Compile(withRows);
            Check(!plan.Stages.Any(s => s.Id.StartsWith("db-seed-")),
                "bughunt-db: sampled entity gets no seed stages");
        }

        // Every shipped template must still compile without samples, and
        // every computed (non-aggregate) column of every empty entity
        // must have a seed stage.
        foreach (string name in DatabaseTemplates.Names)
        {
            List<string> errors;
            var template = DatabaseTemplates.Load(name,
                new JObject { ["sampleData"] = false }, out errors, TemplateReader);
            Check(template != null, "bughunt-db: template loads bare: " + name,
                string.Join("; ", errors));
            if (template == null) continue;
            var plan = DatabaseCompiler.Compile(template);
            var missing = new List<string>();
            foreach (var entity in template.Entities)
            {
                if (entity.Rows.Count != 0) continue;
                foreach (var field in entity.Fields)
                    if (field.IsComputed && !field.IsAggregate &&
                        !plan.Stages.Any(s =>
                            s.Tool == "insert_formula" &&
                            (string)s.Args["sheet"] == entity.Sheet &&
                            s.Args["cells"] is JArray &&
                            ((JArray)s.Args["cells"])
                                .OfType<JObject>()
                                .Any(c => (string)c["address"] ==
                                    DatabaseCompiler.ColumnLetter(entity.FieldIndex(field.Key) + 1) + "5")))
                        missing.Add(entity.Key + "." + field.Key);
            }
            Check(missing.Count == 0,
                "bughunt-db: bare template seeds every computed column: " + name,
                string.Join(",", missing));
        }
    }

    private static void SummaryCountColumn()
    {
        // Sales has no typed text field; its only text field is an
        // autoFrom pull (filled-down formula returning ""). The auto
        // count metric must count the typed lookup column (B), never the
        // computed text column (C), or COUNTA reports the full capacity.
        var spec = Parse(
            "{\"title\":\"Database\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"products\",\"sheet\":\"Products\",\"title\":\"Products\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"price\",\"label\":\"Price (AFN)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"Rice (sample)\",\"price\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"product\",\"label\":\"Product\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"products\",\"field\":\"name\"}}," +
            "{\"key\":\"product_name\",\"label\":\"Product name\",\"type\":\"text\",\"autoFrom\":{\"entity\":\"products\",\"matchField\":\"name\",\"valueField\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}]," +
            "\"rows\":[{\"product\":\"Rice (sample)\",\"qty\":2}]}]}",
            "bughunt-db: autoFrom-text spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        var rows = summary == null ? null : (JArray)summary.Args["rows"];
        // Metrics: products count, sales count (no totals requested).
        var cell = rows == null || rows.Count < 2 ? null : rows[1][1] as JObject;
        string formula = cell == null ? "" : (string)cell["formula"] ?? "";
        Check(formula.Contains("'Sales'!$B$5:$B$"),
            "bughunt-db: summary count uses typed lookup column", formula);
        Check(!formula.Contains("'Sales'!$C$"),
            "bughunt-db: summary count never COUNTA autoFrom text column", formula);
    }

    private static void CreateTableGuard()
    {
        // Long sample text: spec is under the 60000-char parser cap but
        // the create stage arguments exceed ExcelTableBuilder's 32000.
        var row = new JObject();
        foreach (string key in new[] { "a", "b", "c", "d" })
            row[key] = new string('x', 450);
        var rows = new JArray();
        for (int i = 0; i < 20; i++) rows.Add(row.DeepClone());
        var bigText = new JObject
        {
            ["title"] = "Database", ["language"] = "en",
            ["entities"] = new JArray(new JObject
            {
                ["key"] = "items", ["sheet"] = "Items", ["title"] = "Items",
                ["fields"] = new JArray(new[] { "a", "b", "c", "d" }.Select(k =>
                    new JObject { ["key"] = k, ["label"] = k.ToUpperInvariant(), ["type"] = "text" })),
                ["rows"] = rows
            })
        };
        var spec = Parse(bigText.ToString(), "bughunt-db: long-sample spec parses");
        if (spec != null)
        {
            string error = null;
            try { DatabaseCompiler.Compile(spec); }
            catch (ArgumentException ex) { error = ex.Message; }
            Check(error != null && error.Contains("32000") && error.Contains("Fix:"),
                "bughunt-db: oversized create arguments are a compile-time repair hint", error);
        }

        // Auto summary metrics past the 50-row table bound: 4 entities x
        // (count + 14 totals) = 60 metric rows. Auto generation now
        // caps at MaxMetrics (counts first) so composed systems build
        // instead of dying in the stage guard (db0337).
        var entities = new JArray();
        for (int e = 0; e < 4; e++)
        {
            var fields = new JArray(new JObject
                { ["key"] = "name", ["label"] = "Name", ["type"] = "text" });
            for (int f = 1; f <= 14; f++)
                fields.Add(new JObject
                {
                    ["key"] = "f" + f, ["label"] = "Amount " + f + " (AFN)",
                    ["type"] = "money", ["total"] = true
                });
            entities.Add(new JObject
            {
                ["key"] = "entity" + e, ["sheet"] = "Sheet" + e,
                ["title"] = "Sheet" + e, ["fields"] = fields, ["rows"] = new JArray()
            });
        }
        var manyMetrics = Parse(new JObject
        {
            ["title"] = "Database", ["language"] = "en", ["entities"] = entities
        }.ToString(), "bughunt-db: many-totals spec parses");
        if (manyMetrics != null)
        {
            var plan = DatabaseCompiler.Compile(manyMetrics);
            Check(manyMetrics.Summary.Metrics.Count <=
                      DatabaseSpecParser.MaxMetrics &&
                  plan.Stages.Any(st => st.Id == "db-summary"),
                "bughunt-db: oversized auto summary capped, build compiles",
                manyMetrics.Summary.Metrics.Count.ToString());
        }

        // Code-built spec past the 24-header bound (snapshot helpers +
        // inserted id reach this through the parser too).
        var wide = new DatabaseSpec { Title = "Database", Language = "en" };
        var entity = new DbEntity { Key = "wide", Sheet = "Wide", Title = "Wide" };
        for (int i = 0; i < 25; i++)
            entity.Fields.Add(new DbField
                { Key = "f" + i, Label = "Field " + i, Type = "text" });
        wide.Entities.Add(entity);
        string wideError = null;
        try { DatabaseCompiler.Compile(wide); }
        catch (ArgumentException ex) { wideError = ex.Message; }
        Check(wideError != null && wideError.Contains("24 headers") &&
              wideError.Contains("Fix:"),
            "bughunt-db: over-wide table is a compile-time repair hint", wideError);
    }

    private static void TypeCrashHints()
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"Database\",\"language\":\"en\",\"compose\":[\"customer\"]," +
            "\"entities\":[{\"primitive\":{\"x\":1}}]}", out errors);
        Check(spec == null && errors.Any(e => e.Contains("primitive")),
            "bughunt-db: object primitive is a repair hint, not a crash",
            string.Join("; ", errors));

        var template = DatabaseTemplates.Load("shop",
            new JObject { ["language"] = new JObject() }, out errors, TemplateReader);
        Check(template == null && errors.Any(e => e.Contains("language must be a JSON string")),
            "bughunt-db: object template language is a repair hint, not a crash",
            string.Join("; ", errors));
    }

    private static void StageIdBound()
    {
        // Distinct long field keys sharing the truncation prefix
        // (code-built spec) produce colliding long stage ids;
        // repeated shortening must stay within 40 chars and
        // unique. (Truly duplicate keys are refused by
        // GuardSpecBounds: Field(key) would be ambiguous.)
        var spec = new DatabaseSpec { Title = "Database", Language = "en" };
        var entity = new DbEntity { Key = "e", Sheet = "Sheet", Title = "Sheet" };
        entity.Fields.Add(new DbField
            { Key = "a_very_long_field_key_for_testing_one", Label = "One", Type = "text" });
        entity.Fields.Add(new DbField
            { Key = "a_very_long_field_key_for_testing_two", Label = "Two", Type = "text" });
        entity.Fields.Add(new DbField
            { Key = "a_very_long_field_key_for_testing_three", Label = "Three", Type = "text" });
        spec.Entities.Add(entity);
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.All(s => s.Id.Length <= 40),
            "bughunt-db: repeated stage-id shortening stays <=40",
            string.Join(",", plan.Stages.Where(s => s.Id.Length > 40).Select(s => s.Id)));
        Check(plan.Stages.Select(s => s.Id).Distinct().Count() == plan.Stages.Count,
            "bughunt-db: shortened stage ids stay unique");
    }

    private static void ExponentEvaluation()
    {
        var spec = Parse(
            "{\"title\":\"Database\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\",\"fields\":[" +
            "{\"key\":\"fee\",\"label\":\"Fee (AFN)\",\"type\":\"money\"}," +
            "{\"key\":\"big\",\"label\":\"Big (AFN)\",\"type\":\"formula\",\"formula\":\"{fee}*1000000000000\",\"total\":true}," +
            "{\"key\":\"plus_one\",\"label\":\"Plus one (AFN)\",\"type\":\"formula\",\"formula\":\"{big}+1\",\"total\":true}]," +
            "\"rows\":[{\"fee\":1000}]}]}",
            "bughunt-db: chained large formula spec parses");
        if (spec == null) return;
        var entity = spec.Entities[0];
        double value;
        bool ok = DatabaseCompiler.TryEvaluateFormula(spec, entity,
            entity.Field("plus_one"), entity.Rows[0], out value);
        // 1000 * 10^12 + 1, exact in double (< 2^53): the
        // exponent-form intermediate must not swallow the +1.
        Check(ok && value == 1000000000000001d,
            "bughunt-db: chained formula evaluates through exponent form",
            ok ? value.ToString("R") : "evaluation failed");
    }

    private static void Pre1900Date()
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"Database\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"events\",\"sheet\":\"Events\",\"title\":\"Events\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"when\",\"label\":\"When\",\"type\":\"date\"}]," +
            "\"rows\":[{\"name\":\"Old (sample)\",\"when\":\"1899-12-31\"}]}]}",
            out errors);
        Check(spec == null && errors.Any(e => e.Contains("1900-01-01")),
            "bughunt-db: pre-1900 Gregorian date is a repair hint",
            string.Join("; ", errors));

        var okSpec = Parse(
            "{\"title\":\"Database\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"events\",\"sheet\":\"Events\",\"title\":\"Events\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"when\",\"label\":\"When\",\"type\":\"date\"}]," +
            "\"rows\":[{\"name\":\"Early (sample)\",\"when\":\"1900-01-15\"}]}]}",
            "bughunt-db: Jan-1900 Gregorian date still parses");
        Check(okSpec != null, "bughunt-db: Jan-1900 date spec is usable");
    }
}
