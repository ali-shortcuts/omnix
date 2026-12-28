using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db1437d26: next semantic-mirror siblings for programmatic specs.
// Parser refuses these; compiler let them compile to silent drops,
// circular formulas, dead metrics or wrong totals.
internal static class BughuntDb1437d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        SpecIdentity();
        KeyAndIdIdentity();
        TotalSemantics();
        AlternativesAndSnapshotSelf();
        FormulaCycle();
        SampleSiblings();
        MetricDeadCriteria();
        AggregateCircularExclude();
    }

    private static DatabaseSpec ParseOk(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static bool Throws(DatabaseSpec spec)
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

    private const string PullJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
        "{\"key\":\"customers\",\"sheet\":\"Customers\"," +
        "\"title\":\"Customers\",\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"rate\",\"label\":\"Rate\",\"type\":\"money\"}]," +
        "\"rows\":[{\"name\":\"Ahmad\",\"rate\":50}]}," +
        "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\"," +
        "\"fields\":[{\"key\":\"customer\",\"label\":\"Customer\"," +
        "\"type\":\"lookup\",\"lookup\":{\"entity\":\"customers\"," +
        "\"field\":\"name\"}},{\"key\":\"rate\",\"label\":\"Rate\"," +
        "\"type\":\"money\",\"snapshotFrom\":{\"entity\":" +
        "\"customers\",\"matchField\":\"name\",\"valueField\":" +
        "\"rate\"}}],\"rows\":[{\"customer\":\"Ahmad\"}]}]}";

    private static DbField F(DatabaseSpec s, string e, string k)
    {
        return s.Entities.First(x => x.Key == e)
            .Fields.First(f => f.Key == k);
    }

    private static void SpecIdentity()
    {
        var spec = ParseOk(ItemsJson, "db1437d26: spec fixture");
        if (spec == null) return;
        spec.Language = "de";
        Check(Throws(spec), "db1437d26: language de refused (not silently Persian)");
        spec.Language = "en";
        spec.Title = "";
        Check(Throws(spec), "db1437d26: blank spec title refused");
        spec.Title = new string('x', 121);
        Check(Throws(spec), "db1437d26: over-long spec title refused");
        spec.Title = "=SUM(A1)";
        Check(Throws(spec), "db1437d26: formula spec title refused");
        spec.Title = "T";
        spec.Kind = new string('k', 41);
        Check(Throws(spec), "db1437d26: over-long kind refused");
        spec.Kind = "custom";
        Check(!Throws(spec), "db1437d26: restored spec compiles");
    }

    private static void KeyAndIdIdentity()
    {
        var spec = ParseOk(ItemsJson, "db1437d26: key fixture");
        if (spec == null) return;
        var items = spec.Entities[0];
        items.Fields.Add(new DbField
            { Key = "Bad Key", Label = "Bad", Type = "text" });
        Check(Throws(spec), "db1437d26: non-snake field key refused");
        items.Fields.RemoveAt(items.Fields.Count - 1);
        items.Title = " ";
        Check(Throws(spec), "db1437d26: blank entity title refused");
        items.Title = new string('t', 121);
        Check(Throws(spec), "db1437d26: over-long entity title refused");
        items.Title = "Items";
        var name = F(spec, "items", "name");
        name.Label = new string('L', 61);
        Check(Throws(spec), "db1437d26: label over 60 refused");
        name.Label = "Name";
        items.Fields.Add(new DbField
            { Key = "id2", Label = "ID2", Type = "id" });
        Check(Throws(spec), "db1437d26: two id fields refused");
        items.Fields.RemoveAt(items.Fields.Count - 1);
        Check(!Throws(spec), "db1437d26: one id field compiles");
        items.Key = "Items!";
        Check(Throws(spec), "db1437d26: non-snake entity key refused");
    }

    private static void TotalSemantics()
    {
        var spec = ParseOk(ItemsJson, "db1437d26: total fixture");
        if (spec == null) return;
        var items = spec.Entities[0];
        items.Fields.Add(new DbField
        {
            Key = "discount", Label = "Discount percent",
            Type = "number", Total = true
        });
        Check(Throws(spec), "db1437d26: total on percent refused");
        items.Fields.RemoveAt(items.Fields.Count - 1);
        items.Fields.Add(new DbField
        {
            Key = "seq", Label = "Seq", Type = "formula",
            Formula = "{id}*1"
        });
        items.Fields.Add(new DbField
        {
            Key = "doubled", Label = "Doubled", Type = "formula",
            Formula = "{seq}*2", Total = true
        });
        Check(Throws(spec),
            "db1437d26: total on id-derived formula refused");
        items.Fields[items.Fields.Count - 1].Total = false;
        Check(!Throws(spec), "db1437d26: id-derived without total compiles");
    }

    private static void AlternativesAndSnapshotSelf()
    {
        var spec = ParseOk(PullJson, "db1437d26: pull fixture");
        if (spec == null) return;
        Check(!Throws(spec), "db1437d26: snapshot fixture compiles");
        var rate = F(spec, "sales", "rate");
        rate.AutoFromEntity = "customers";
        rate.AutoFromMatchField = "name";
        rate.AutoFromValueField = "rate";
        Check(Throws(spec),
            "db1437d26: autoFrom+snapshotFrom both refused");
        rate.AutoFromEntity = null;
        rate.AutoFromMatchField = null;
        rate.AutoFromValueField = null;
        // aggregate + formula both set: formula silently ignored.
        var spec2 = ParseOk(ItemsJson, "db1437d26: agg+formula fixture");
        if (spec2 == null) return;
        spec2.Entities[0].Fields.Add(new DbField
        {
            Key = "stock", Label = "Stock", Type = "formula",
            Formula = "{fee}-{paid}",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
            {
                new AggregateTerm { Entity = "items",
                    MatchField = "name", ValueField = "fee",
                    Sign = -1 }
            }
        });
        Check(Throws(spec2),
            "db1437d26: aggregate+formula both refused");
    }

    private static void FormulaCycle()
    {
        var spec = ParseOk(ItemsJson, "db1437d26: cycle fixture");
        if (spec == null) return;
        var items = spec.Entities[0];
        items.Fields.Add(new DbField { Key = "aa", Label = "AA",
            Type = "formula", Formula = "{bb}+1" });
        items.Fields.Add(new DbField { Key = "bb", Label = "BB",
            Type = "formula", Formula = "{aa}+1" });
        Check(Throws(spec), "db1437d26: formula cycle aa<->bb refused");
        items.Fields[items.Fields.Count - 1].Formula = "{fee}+1";
        Check(!Throws(spec), "db1437d26: acyclic chain compiles");
    }

    private static void SampleSiblings()
    {
        var spec = ParseOk(ItemsJson, "db1437d26: sample fixture");
        if (spec == null) return;
        var items = spec.Entities[0];
        items.Fields.Add(new DbField { Key = "bal", Label = "Bal",
            Type = "formula", Formula = "{fee}-{paid}" });
        items.Rows[0]["bal"] = 999;
        Check(Throws(spec),
            "db1437d26: computed field in sample row refused");
        items.Rows[0].Remove("bal");
        items.Fields.Add(new DbField { Key = "day", Label = "Day",
            Type = "date" });
        items.Rows[0]["day"] = "2024-07-15";
        Check(!Throws(spec), "db1437d26: valid date sample compiles");
        // lookup sample matching no catalogue sample: pull blank.
        var pull = ParseOk(PullJson, "db1437d26: lookup sample fixture");
        if (pull == null) return;
        var sales = pull.Entities.First(e => e.Key == "sales");
        sales.Rows[0]["customer"] = "Nobody";
        Check(Throws(pull),
            "db1437d26: lookup sample not in catalogue refused");
        sales.Rows[0]["customer"] = "Ahmad";
        // duplicate catalogue match-key samples share one pull.
        var customers = pull.Entities.First(e => e.Key == "customers");
        customers.Rows.Add(new JObject
            { ["name"] = "ahmad", ["rate"] = 99 });
        Check(Throws(pull),
            "db1437d26: duplicate match-key sample refused");
        customers.Rows.RemoveAt(1);
        Check(!Throws(pull), "db1437d26: restored pull samples compile");
    }

    private static void MetricDeadCriteria()
    {
        var spec = ParseOk(ItemsJson, "db1437d26: metric fixture");
        if (spec == null) return;
        var m = spec.Summary.Metrics[0];
        m.Aggregate = "countif"; m.Field = "kind";
        m.Criteria = "Cheque";
        Check(Throws(spec),
            "db1437d26: countif criteria not a choice refused");
        m.Criteria = "Cash";
        Check(!Throws(spec), "db1437d26: countif choice criteria compiles");
        m.Field = "fee"; m.Criteria = "lots";
        Check(Throws(spec),
            "db1437d26: countif text criteria on money refused");
        m.Aggregate = "sum"; m.Field = "fee"; m.Criteria = null;
        spec.Entities[0].Fields.Add(new DbField
        {
            Key = "discount", Label = "Discount percent",
            Type = "number"
        });
        m.Field = "discount";
        Check(Throws(spec), "db1437d26: sum over percent refused");
        m.Aggregate = "average";
        Check(!Throws(spec), "db1437d26: average over percent compiles");
    }

    private static void AggregateCircularExclude()
    {
        var spec = ParseOk(ItemsJson, "db1437d26: aggregate fixture");
        if (spec == null) return;
        var items = spec.Entities[0];
        var stock = new DbField
        {
            Key = "stock", Label = "Stock", Type = "formula",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
            {
                new AggregateTerm { Entity = "items",
                    MatchField = "name", ValueField = "stock",
                    Sign = -1 }
            }
        };
        items.Fields.Add(stock);
        Check(Throws(spec),
            "db1437d26: aggregate summing own computed field refused");
        stock.AggregateTerms[0].ValueField = "fee";
        stock.AggregateTerms[0].ExcludeField = "kind";
        stock.AggregateTerms[0].ExcludeValues = new[] { "Cheque" };
        Check(Throws(spec),
            "db1437d26: excludeValues typo not a choice refused");
        stock.AggregateTerms[0].ExcludeValues = new[] { "Card" };
        Check(!Throws(spec),
            "db1437d26: typed self-aggregate with real exclude compiles");
    }
}
