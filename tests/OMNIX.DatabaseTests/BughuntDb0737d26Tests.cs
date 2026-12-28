using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db0737d26 (2026-12-26 07:37 Kabul, database lane), fresh hunt:
// (1) db0707 removed the "@" text format from the autoFrom
//     text formula CELL, but FormatStages still applied "@"
//     to the whole autoFrom text column range, and fill-down
//     then copies the formula into text-formatted cells —
//     the exact inert-formula shape the table builder bans.
// (2) required/unique on a computed field (id/formula/
//     autoFrom) was silently dropped by the guard-CF stage
//     (IsComputed skip), like total:true on a text column
//     once was: no guard, no repair hint.
// (3) Programmatic specs: sample rows beyond capacity
//     compiled clean (create cap is 50, capacity can be 20),
//     so totals/format/validation ranges ended above sample
//     rows and the totals row overwrote one.
// (4) Programmatic duplicate entity keys silently dropped
//     the second entity in DependencyOrder (state dict keyed
//     by entity key); duplicate field keys made placeholder
//     and list-column lookups ambiguous. Neither refused.
// (5) Sheet name with '|' parsed clean (Excel allows it)
//     but OMNIX formula safety reads 'a|b'!A1 as a DDE
//     topic, so every cross-sheet formula died mid-build
//     at apply. Compile-time formula guard also mirrored
//     only '=' + 8192, never the builder's own validators.
// (6) Programmatic lookup/autoFrom/metric targets that do
//     not exist must refuse with ArgumentException, never
//     NullReference, before any write.
internal static class BughuntDb0737d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        AutoFromTextFormatRange();
        RequiredUniqueComputed();
        RowsExceedCapacity();
        DuplicateKeysProgrammatic();
        FormulaMirrorGuard();
        MissingTargetsProgrammatic();
    }

    private static DatabaseSpec ParseOk(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static bool ParseFails(string json)
    {
        List<string> errors;
        return DatabaseSpecParser.Parse(json, out errors) == null &&
               errors.Count > 0;
    }

    private static bool CompileThrowsArgument(DatabaseSpec spec)
    {
        try { DatabaseCompiler.Compile(spec); return false; }
        catch (Exception ex) { return ex is ArgumentException; }
    }

    private const string AutoFromJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
        "{\"key\":\"customers\",\"sheet\":\"Customers\"," +
        "\"title\":\"Customers\",\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"province\",\"label\":\"Province\"," +
        "\"type\":\"text\"}],\"rows\":[{\"name\":\"Ahmad\"," +
        "\"province\":\"Kabul\"}]}," +
        "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\"," +
        "\"fields\":[{\"key\":\"customer\",\"label\":\"Customer\"," +
        "\"type\":\"lookup\",\"required\":true,\"lookup\":{\"entity\":\"customers\"," +
        "\"field\":\"name\"}}," +
        "{\"key\":\"province\",\"label\":\"Province\"," +
        "\"type\":\"text\",\"autoFrom\":{\"entity\":\"customers\"," +
        "\"matchField\":\"name\",\"valueField\":\"province\"}}," +
        "{\"key\":\"amount\",\"label\":\"Amount\",\"type\":\"money\"}]," +
        "\"rows\":[{\"customer\":\"Ahmad\",\"amount\":100}]}]}";

    private static void AutoFromTextFormatRange()
    {
        var spec = ParseOk(AutoFromJson,
            "db0737d26: autoFrom fixture parses (lookup required ok)");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        // Sales columns: A id (inserted), B customer (lookup
        // input), C province (autoFrom text formula), D amount.
        var formats = plan.Stages
            .Where(s => s.Tool == "format_range" &&
                        (string)s.Args["sheet"] == "Sales")
            .ToList();
        bool lookupKeepsText = formats.Any(s =>
            ((string)s.Args["address"]).StartsWith("B") &&
            (string)s.Args["numberFormat"] == "@");
        bool autoFromNoText = formats
            .Where(s => ((string)s.Args["address"]).StartsWith("C"))
            .All(s => (string)s.Args["numberFormat"] != "@");
        Check(lookupKeepsText,
            "db0737d26: lookup input column keeps @ text format");
        Check(autoFromNoText && formats.Any(s =>
                ((string)s.Args["address"]).StartsWith("C")),
            "db0737d26: autoFrom text formula column has no @ format range",
            string.Join(" | ", formats.Select(s =>
                (string)s.Args["address"] + "=" +
                ((string)s.Args["numberFormat"] ?? "(none)"))));
    }

    private static string OneEntityJson(string fields)
    {
        return "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[" + fields + "]}]}";
    }

    private static void RequiredUniqueComputed()
    {
        string money = "{\"key\":\"fee\",\"label\":\"Fee\",\"type\":\"money\"}";
        Check(ParseFails(OneEntityJson(money +
            ",{\"key\":\"bal\",\"label\":\"Bal\",\"type\":\"formula\"," +
            "\"formula\":\"{fee}*2\",\"required\":true}")),
            "db0737d26: required on formula field refused");
        Check(ParseFails(OneEntityJson(money +
            ",{\"key\":\"bal\",\"label\":\"Bal\",\"type\":\"formula\"," +
            "\"formula\":\"{fee}*2\",\"unique\":true}")),
            "db0737d26: unique on formula field refused");
        Check(ParseFails(OneEntityJson(
            "{\"key\":\"id\",\"label\":\"ID\",\"type\":\"id\",\"unique\":true}," +
            money)),
            "db0737d26: unique on id field refused");
        Check(ParseFails(OneEntityJson(
            "{\"key\":\"id\",\"label\":\"ID\",\"type\":\"id\",\"required\":true}," +
            money)),
            "db0737d26: required on id field refused");
        // autoFrom text required: same silent drop.
        string autoRequired = AutoFromJson.Replace(
            "\"type\":\"text\",\"autoFrom\"",
            "\"type\":\"text\",\"required\":true,\"autoFrom\"");
        Check(ParseFails(autoRequired),
            "db0737d26: required on autoFrom field refused");
        // Input fields keep both guards.
        Check(!ParseFails(OneEntityJson(
            "{\"key\":\"code\",\"label\":\"Code\",\"type\":\"text\"," +
            "\"required\":true,\"unique\":true}," + money)),
            "db0737d26: required+unique on text field still parse");
    }

    private static void RowsExceedCapacity()
    {
        var spec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"capacity\":20," +
            "\"entities\":[{\"key\":\"items\",\"sheet\":\"Items\"," +
            "\"title\":\"Items\",\"fields\":[{\"key\":\"name\"," +
            "\"label\":\"Name\",\"type\":\"text\"}]}]}",
            "db0737d26: capacity fixture parses");
        if (spec == null) return;
        var entity = spec.Entities[0];
        for (int i = 0; i < 20; i++)
            entity.Rows.Add(new JObject { ["name"] = "n" + i });
        Check(!CompileThrowsArgument(spec),
            "db0737d26: rows == capacity still compiles");
        for (int i = 20; i < 30; i++)
            entity.Rows.Add(new JObject { ["name"] = "n" + i });
        Check(CompileThrowsArgument(spec),
            "db0737d26: rows beyond capacity refused at compile");
    }

    private static void DuplicateKeysProgrammatic()
    {
        var spec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"one\",\"sheet\":\"One\",\"title\":\"One\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}]}," +
            "{\"key\":\"two\",\"sheet\":\"Two\",\"title\":\"Two\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}]}]}",
            "db0737d26: duplicate-key fixture parses");
        if (spec == null) return;
        spec.Entities[1].Key = "one";
        Check(CompileThrowsArgument(spec),
            "db0737d26: duplicate entity keys refused, not dropped");
        spec.Entities[1].Key = "two";
        Check(!CompileThrowsArgument(spec),
            "db0737d26: distinct entity keys still compile");
        spec.Entities[0].Fields.Add(new DbField
        {
            Key = "name", Label = "Other Name", Type = "text"
        });
        Check(CompileThrowsArgument(spec),
            "db0737d26: duplicate field keys refused at compile");
        spec.Entities[0].Fields.RemoveAt(1);
        spec.Entities[0].Key = null;
        Check(CompileThrowsArgument(spec),
            "db0737d26: null entity key refused cleanly");
    }

    private static void FormulaMirrorGuard()
    {
        var spec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"kind\",\"label\":\"Kind\"," +
            "\"type\":\"choice\",\"choices\":[\"Cash\",\"Card\"]}]}]," +
            "\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
            "\"metrics\":[{\"label\":\"Cash count\",\"entity\":\"items\"," +
            "\"aggregate\":\"countif\",\"field\":\"kind\"," +
            "\"criteria\":\"Cash\"}]}}",
            "db0737d26: metric fixture parses");
        if (spec == null) return;
        Check(!CompileThrowsArgument(spec),
            "db0737d26: short metric criteria still compiles");
        // A 300-char criteria is chunked into <=200-char
        // constants by FormulaCatalog: legal, must compile.
        spec.Summary.Metrics[0].Criteria = new string('x', 300);
        Check(!CompileThrowsArgument(spec),
            "db0737d26: 300-char metric criteria chunked, compiles");
        spec.Summary.Metrics[0].Criteria = "Cash";
        // '|' sheet: parser refuses with a repair hint, and a
        // programmatic rename refuses at compile before any
        // write (summary formula references the sheet).
        Check(ParseFails(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items|2024\"," +
            "\"title\":\"Items\",\"fields\":[{\"key\":\"name\"," +
            "\"label\":\"Name\",\"type\":\"text\"}]}]}"),
            "db0737d26: pipe in sheet name refused at parse");
        spec.Entities[0].Sheet = "Items|2024";
        Check(CompileThrowsArgument(spec),
            "db0737d26: pipe sheet refused at compile, not mid-build");
        spec.Entities[0].Sheet = "Items";
        Check(!CompileThrowsArgument(spec),
            "db0737d26: plain sheet name still compiles");
    }

    private static void MissingTargetsProgrammatic()
    {
        var spec = ParseOk(AutoFromJson,
            "db0737d26: missing-target fixture parses");
        if (spec == null) return;
        var sales = spec.Entities.First(e => e.Key == "sales");
        var lookup = sales.Fields.First(f => f.Key == "customer");
        string saved = lookup.LookupEntity;
        lookup.LookupEntity = "ghost";
        Check(CompileThrowsArgument(spec),
            "db0737d26: lookup to missing entity refused cleanly");
        lookup.LookupEntity = saved;
        var pull = sales.Fields.First(f => f.Key == "province");
        pull.AutoFromEntity = "ghost";
        Check(CompileThrowsArgument(spec),
            "db0737d26: autoFrom missing entity refused cleanly");
        pull.AutoFromEntity = "customers";
        pull.AutoFromValueField = "ghost";
        Check(CompileThrowsArgument(spec),
            "db0737d26: autoFrom missing value field refused cleanly");
        pull.AutoFromValueField = "province";
        Check(!CompileThrowsArgument(spec),
            "db0737d26: restored targets still compile");

        var metricSpec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\"}]}]," +
            "\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
            "\"metrics\":[{\"label\":\"Count\",\"entity\":\"items\"," +
            "\"aggregate\":\"count\"}]}}",
            "db0737d26: metric-target fixture parses");
        if (metricSpec == null) return;
        metricSpec.Summary.Metrics[0].Entity = "ghost";
        Check(CompileThrowsArgument(metricSpec),
            "db0737d26: metric on missing entity refused cleanly");
        metricSpec.Summary.Metrics[0].Entity = "items";
        metricSpec.Summary.Metrics[0].Aggregate = "countif";
        metricSpec.Summary.Metrics[0].Field = "ghost";
        metricSpec.Summary.Metrics[0].Criteria = "x";
        Check(CompileThrowsArgument(metricSpec),
            "db0737d26: metric on missing field refused cleanly");
        metricSpec.Summary.Metrics[0].Aggregate = "count";
        metricSpec.Summary.Metrics[0].Field = null;
        metricSpec.Summary.Metrics[0].Criteria = null;
        var items = metricSpec.Entities[0];
        items.Fields.Add(new DbField
        {
            Key = "stock", Label = "Stock", Type = "formula",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
            {
                new AggregateTerm
                {
                    Entity = "ghost", MatchField = "name", Sign = -1
                }
            }
        });
        Check(CompileThrowsArgument(metricSpec),
            "db0737d26: aggregate term on missing entity refused cleanly");
        items.Fields.RemoveAt(items.Fields.Count - 1);
        items.Fields.Add(new DbField
        {
            Key = "rate", Label = "Rate", Type = "money",
            SnapshotFromEntity = "ghost",
            SnapshotFromMatchField = "name",
            SnapshotFromValueField = "name"
        });
        Check(CompileThrowsArgument(metricSpec),
            "db0737d26: snapshotFrom missing entity refused cleanly");
        items.Fields.RemoveAt(items.Fields.Count - 1);
        items.Fields.Add(new DbField
        {
            Key = "bal", Label = "Bal", Type = "formula",
            Formula = "{ghost}*2"
        });
        Check(CompileThrowsArgument(metricSpec),
            "db0737d26: formula ghost placeholder refused cleanly");
        items.Fields.RemoveAt(items.Fields.Count - 1);
        metricSpec.Summary.Metrics[0].Aggregate = "median";
        Check(CompileThrowsArgument(metricSpec),
            "db0737d26: unknown metric aggregate refused cleanly");
        metricSpec.Summary.Metrics[0].Aggregate = "count";
        items.Fields.Add(new DbField
        {
            Key = "weird", Label = "Weird", Type = "blob"
        });
        Check(CompileThrowsArgument(metricSpec),
            "db0737d26: unknown field type refused cleanly");
    }
}
