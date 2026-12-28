using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db1407d26 (2026-12-26 14:07 Kabul, database lane), fresh hunt:
// programmatic specs (templates/composition/post-mutation) bypass
// DatabaseSpecParser's semantic guards; the compiler mirrored
// bounds/references (db0737) but not the meaning guards, so:
// (1) malformed/self/non-numeric/constant formula fields compiled
//     into invalid or circular Excel formulas (or crashed).
// (2) total on text/id and required/unique on computed fields
//     were silently dropped, exactly the parser's silent-drop
//     class fixed at parse time in db0737.
// (3) autoFrom/snapshotFrom without the companion lookup field
//     crashed with InvalidOperationException (First()) or
//     silently dropped the also2 dimension; value-field type
//     mismatch pulled text into money columns (totals sum 0).
// (4) lookup onto its own entity / onto a numeric field compiled
//     a drop-down whose text can never MATCH.
// (5) summary metrics: sum/average over text or id, sumif over a
//     text sumField, countif with no criteria, duplicate or
//     formula-looking labels compiled to plausible wrong zeros.
// (6) aggregate terms: sign 0/5, missing selfMatchField, text
//     base/value fields compiled to wrong derived totals.
// (7) sample rows: choice value outside the list, text in a
//     money cell, invalid jalali-date text compiled clean and
//     landed as wrong-typed cells under the validation.
// (8) formula-looking/unsafe field labels and entity titles
//     passed the header guard (blank/dup/length only) and died
//     in the table builder mid-build.
internal static class BughuntDb1407d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        FormulaShapeProgrammatic();
        SilentDropProgrammatic();
        PullCompanionProgrammatic();
        LookupTargetProgrammatic();
        MetricSemanticsProgrammatic();
        AggregateSemanticsProgrammatic();
        SampleRowTypesProgrammatic();
        LabelTitleProgrammatic();
    }

    private static DatabaseSpec ParseOk(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static bool CompileThrowsArgument(DatabaseSpec spec)
    {
        try { DatabaseCompiler.Compile(spec); return false; }
        catch (Exception ex) { return ex is ArgumentException; }
    }

    private const string ItemsJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
        "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
        "\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"fee\",\"label\":\"Fee\",\"type\":\"money\"}," +
        "{\"key\":\"paid\",\"label\":\"Paid\",\"type\":\"money\"}," +
        "{\"key\":\"kind\",\"label\":\"Kind\",\"type\":\"choice\"," +
        "\"choices\":[\"Cash\",\"Card\"]}]," +
        "\"rows\":[{\"name\":\"A\",\"fee\":100,\"paid\":40," +
        "\"kind\":\"Cash\"}]}]," +
        "\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
        "\"metrics\":[{\"label\":\"Count\",\"entity\":\"items\"," +
        "\"aggregate\":\"count\"}]}}";

    private static DbField Field(DatabaseSpec spec, string entity,
        string key)
    {
        return spec.Entities.First(e => e.Key == entity)
            .Fields.First(f => f.Key == key);
    }

    private static void FormulaShapeProgrammatic()
    {
        var spec = ParseOk(ItemsJson,
            "db1407d26: formula fixture parses");
        if (spec == null) return;
        var items = spec.Entities[0];
        var bal = new DbField
        {
            Key = "bal", Label = "Bal", Type = "formula",
            Formula = "{fee}-{paid}"
        };
        items.Fields.Add(bal);
        Check(!CompileThrowsArgument(spec),
            "db1407d26: well-formed formula still compiles");
        foreach (string bad in new[]
        {
            null, "", "  ", "100", "{bal}+1", "{name}+1",
            "{fee}+", "SUM({fee})", "{fee}/0", "({fee}",
            "{fee} {paid}", "{fee}+" + new string('(', 40) +
                "{paid}" + new string(')', 40)
        })
        {
            bal.Formula = bad;
            Check(CompileThrowsArgument(spec),
                "db1407d26: formula '" +
                (bad == null ? "(null)" :
                    bad.Length > 24 ? bad.Substring(0, 24) : bad) +
                "' refused at compile");
        }
        bal.Formula = "{fee}-{paid}";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: restored formula compiles again");
    }

    private static void SilentDropProgrammatic()
    {
        var spec = ParseOk(ItemsJson,
            "db1407d26: silent-drop fixture parses");
        if (spec == null) return;
        var name = Field(spec, "items", "name");
        name.Total = true;
        Check(CompileThrowsArgument(spec),
            "db1407d26: total on text refused at compile");
        name.Total = false;
        var kind = Field(spec, "items", "kind");
        kind.Total = true;
        Check(CompileThrowsArgument(spec),
            "db1407d26: total on choice refused at compile");
        kind.Total = false;
        var fee = Field(spec, "items", "fee");
        fee.Total = true;
        Check(!CompileThrowsArgument(spec),
            "db1407d26: total on money still compiles");
        fee.Total = false;
        var items = spec.Entities[0];
        var bal = new DbField
        {
            Key = "bal", Label = "Bal", Type = "formula",
            Formula = "{fee}-{paid}", Required = true
        };
        items.Fields.Add(bal);
        Check(CompileThrowsArgument(spec),
            "db1407d26: required on formula refused at compile");
        bal.Required = false;
        bal.Unique = true;
        Check(CompileThrowsArgument(spec),
            "db1407d26: unique on formula refused at compile");
        bal.Unique = false;
        Check(!CompileThrowsArgument(spec),
            "db1407d26: plain formula field compiles again");
    }

    private const string PullJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
        "{\"key\":\"customers\",\"sheet\":\"Customers\"," +
        "\"title\":\"Customers\",\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"province\",\"label\":\"Province\"," +
        "\"type\":\"text\"},{\"key\":\"rate\",\"label\":\"Rate\"," +
        "\"type\":\"money\"}],\"rows\":[{\"name\":\"Ahmad\"," +
        "\"province\":\"Kabul\",\"rate\":50}]}," +
        "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\"," +
        "\"fields\":[{\"key\":\"customer\",\"label\":\"Customer\"," +
        "\"type\":\"lookup\",\"lookup\":{\"entity\":\"customers\"," +
        "\"field\":\"name\"}},{\"key\":\"province\"," +
        "\"label\":\"Province\",\"type\":\"text\",\"autoFrom\":" +
        "{\"entity\":\"customers\",\"matchField\":\"name\"," +
        "\"valueField\":\"province\"}},{\"key\":\"amount\"," +
        "\"label\":\"Amount\",\"type\":\"money\"}]," +
        "\"rows\":[{\"customer\":\"Ahmad\",\"amount\":100}]}]}";

    private static void PullCompanionProgrammatic()
    {
        var spec = ParseOk(PullJson,
            "db1407d26: pull fixture parses");
        if (spec == null) return;
        Check(!CompileThrowsArgument(spec),
            "db1407d26: pull with lookup companion compiles");
        var sales = spec.Entities.First(e => e.Key == "sales");
        var lookup = sales.Fields.First(f => f.Key == "customer");
        sales.Fields.Remove(lookup);
        Check(CompileThrowsArgument(spec),
            "db1407d26: autoFrom without lookup refused cleanly");
        sales.Fields.Insert(0, lookup);
        var pull = sales.Fields.First(f => f.Key == "province");
        pull.Type = "money"; // pulls text province into money
        Check(CompileThrowsArgument(spec),
            "db1407d26: money pull of text value refused");
        pull.Type = "text";
        pull.AutoFromValueField = "rate"; // numeric into text
        Check(CompileThrowsArgument(spec),
            "db1407d26: text pull of numeric value refused");
        pull.AutoFromValueField = "province";
        // also2 dimension without also: silently dropped.
        pull.AutoFromAlso2MatchField = "province";
        pull.AutoFromAlso2SelfField = "amount";
        Check(CompileThrowsArgument(spec),
            "db1407d26: autoFrom also2 without also refused");
        pull.AutoFromAlso2MatchField = null;
        pull.AutoFromAlso2SelfField = null;
        // alsoSelf naming the pulled field itself.
        pull.AutoFromAlsoMatchField = "province";
        pull.AutoFromAlsoSelfField = "province";
        Check(CompileThrowsArgument(spec),
            "db1407d26: autoFrom alsoSelf=self refused");
        pull.AutoFromAlsoMatchField = null;
        pull.AutoFromAlsoSelfField = null;
        Check(!CompileThrowsArgument(spec),
            "db1407d26: restored pull compiles again");
    }

    private static void LookupTargetProgrammatic()
    {
        var spec = ParseOk(PullJson,
            "db1407d26: lookup fixture parses");
        if (spec == null) return;
        var lookup = Field(spec, "sales", "customer");
        lookup.LookupField = "rate"; // numeric target field
        Check(CompileThrowsArgument(spec),
            "db1407d26: lookup onto numeric field refused");
        lookup.LookupField = "name";
        lookup.LookupEntity = "sales";
        lookup.LookupField = "province";
        Check(CompileThrowsArgument(spec),
            "db1407d26: lookup onto own entity refused");
        lookup.LookupEntity = "customers";
        lookup.LookupField = "name";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: restored lookup compiles again");
    }

    private static void MetricSemanticsProgrammatic()
    {
        var spec = ParseOk(ItemsJson,
            "db1407d26: metric fixture parses");
        if (spec == null) return;
        var metric = spec.Summary.Metrics[0];
        metric.Aggregate = "sum";
        metric.Field = "name";
        Check(CompileThrowsArgument(spec),
            "db1407d26: sum over text refused at compile");
        metric.Aggregate = "average";
        Check(CompileThrowsArgument(spec),
            "db1407d26: average over text refused at compile");
        metric.Aggregate = "sum";
        metric.Field = "fee";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: sum over money still compiles");
        metric.Aggregate = "sumif";
        metric.Field = "kind";
        metric.Criteria = "Cash";
        metric.SumField = "name";
        Check(CompileThrowsArgument(spec),
            "db1407d26: sumif over text sumField refused");
        metric.SumField = "fee";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: sumif over money sumField compiles");
        metric.Aggregate = "countif";
        metric.SumField = null;
        metric.Criteria = null;
        Check(CompileThrowsArgument(spec),
            "db1407d26: countif without criteria refused");
        metric.Criteria = "Cash";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: countif with criteria compiles");
        // Duplicate / formula-looking labels.
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "count", Entity = "items",
            Aggregate = "count"
        });
        Check(CompileThrowsArgument(spec),
            "db1407d26: duplicate metric label refused");
        spec.Summary.Metrics[1].Label = "=SUM(A1)";
        Check(CompileThrowsArgument(spec),
            "db1407d26: formula-looking metric label refused");
        spec.Summary.Metrics[1].Label = "Other";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: distinct metric labels compile");
    }

    private static void AggregateSemanticsProgrammatic()
    {
        var spec = ParseOk(ItemsJson,
            "db1407d26: aggregate fixture parses");
        if (spec == null) return;
        var items = spec.Entities[0];
        var stock = new DbField
        {
            Key = "stock", Label = "Stock", Type = "formula",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
            {
                new AggregateTerm
                {
                    Entity = "items", MatchField = "name",
                    ValueField = "fee", Sign = -1
                }
            }
        };
        items.Fields.Add(stock);
        Check(!CompileThrowsArgument(spec),
            "db1407d26: typed self-aggregate still compiles");
        stock.AggregateTerms[0].Sign = 0;
        Check(CompileThrowsArgument(spec),
            "db1407d26: aggregate sign 0 refused");
        stock.AggregateTerms[0].Sign = 5;
        Check(CompileThrowsArgument(spec),
            "db1407d26: aggregate sign 5 refused");
        stock.AggregateTerms[0].Sign = -1;
        stock.AggregateSelfMatchField = null;
        Check(CompileThrowsArgument(spec),
            "db1407d26: aggregate without selfMatch refused");
        stock.AggregateSelfMatchField = "name";
        stock.AggregateBaseField = "name"; // text base
        Check(CompileThrowsArgument(spec),
            "db1407d26: aggregate text baseField refused");
        stock.AggregateBaseField = null;
        stock.AggregateTerms[0].ValueField = "name";
        Check(CompileThrowsArgument(spec),
            "db1407d26: aggregate text valueField refused");
        stock.AggregateTerms[0].ValueField = "fee";
        stock.AggregateTerms[0].ExcludeField = "kind";
        stock.AggregateTerms[0].ExcludeValues = null;
        Check(CompileThrowsArgument(spec),
            "db1407d26: excludeField without values refused");
        stock.AggregateTerms[0].ExcludeValues =
            new[] { "Card" };
        Check(!CompileThrowsArgument(spec),
            "db1407d26: exclude pair compiles again");
    }

    private static void SampleRowTypesProgrammatic()
    {
        var spec = ParseOk(ItemsJson,
            "db1407d26: sample fixture parses");
        if (spec == null) return;
        var items = spec.Entities[0];
        Check(items.Rows.Count > 0,
            "db1407d26: sample row present");
        if (items.Rows.Count == 0) return;
        var row = items.Rows[0];
        row["kind"] = "Cheque";
        Check(CompileThrowsArgument(spec),
            "db1407d26: sample choice outside list refused");
        row["kind"] = "Cash";
        row["fee"] = "lots";
        Check(CompileThrowsArgument(spec),
            "db1407d26: text in money sample refused");
        row["fee"] = true;
        Check(CompileThrowsArgument(spec),
            "db1407d26: boolean in money sample refused");
        row["fee"] = 100;
        row["name"] = 42;
        Check(CompileThrowsArgument(spec),
            "db1407d26: number in text sample refused");
        row["name"] = "A";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: restored sample compiles again");
        // Invalid jalali sample landed as plain text.
        items.Fields.Add(new DbField
        {
            Key = "day", Label = "Day", Type = "jalali-date"
        });
        row["day"] = "1403/13/40";
        Check(CompileThrowsArgument(spec),
            "db1407d26: invalid jalali sample refused");
        row["day"] = "1403/07/15";
        Check(!CompileThrowsArgument(spec),
            "db1407d26: valid jalali sample compiles");
    }

    private static void LabelTitleProgrammatic()
    {
        var spec = ParseOk(ItemsJson,
            "db1407d26: label fixture parses");
        if (spec == null) return;
        var name = Field(spec, "items", "name");
        string saved = name.Label;
        name.Label = "=SUM(A1:A9)";
        Check(CompileThrowsArgument(spec),
            "db1407d26: formula-looking field label refused");
        name.Label = "Na\u0007me";
        Check(CompileThrowsArgument(spec),
            "db1407d26: control char in field label refused");
        name.Label = saved;
        var items = spec.Entities[0];
        string savedTitle = items.Title;
        items.Title = "=SUM(A1:A9)";
        Check(CompileThrowsArgument(spec),
            "db1407d26: formula-looking entity title refused");
        items.Title = savedTitle;
        Check(!CompileThrowsArgument(spec),
            "db1407d26: restored label/title compile again");
    }
}
