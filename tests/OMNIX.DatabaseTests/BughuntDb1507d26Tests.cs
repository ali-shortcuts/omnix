using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db1507d26: next semantic-mirror siblings for programmatic specs.
// Parser refuses these; compiler let them compile to silent drops,
// circular formulas, mixed-currency totals or dead matches.
internal static class BughuntDb1507d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        PayloadType();
        CrossEntityCycle();
        LiveMoneyFeedsTotals();
        MetricPayload();
        MixedDimensions();
        MatchTypeMismatch();
        AggregateValueSemantics();
        SampleAndIdentity();
        PersianDateAndPurity();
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

    private static void PayloadType()
    {
        var spec = ParseOk(ItemsJson, "db1507d26: payload fixture");
        if (spec == null) return;
        var fee = F(spec, "items", "fee");
        fee.Formula = "{paid}*2";
        Check(Throws(spec),
            "db1507d26: formula payload on money refused");
        fee.Formula = null;
        fee.Choices = new List<string> { "Cash", "Card" };
        Check(Throws(spec),
            "db1507d26: choices payload on money refused");
        fee.Choices = null;
        fee.LookupEntity = "items"; fee.LookupField = "name";
        Check(Throws(spec),
            "db1507d26: lookup payload on money refused");
        fee.LookupEntity = null; fee.LookupField = null;
        fee.AggregateBaseField = "paid";
        Check(Throws(spec),
            "db1507d26: aggregate base without terms refused");
        fee.AggregateBaseField = null;
        fee.AutoFromMatchField = "name";
        Check(Throws(spec),
            "db1507d26: autoFrom companion without entity refused");
        fee.AutoFromMatchField = null;
        fee.SnapshotFromValueField = "fee";
        Check(Throws(spec),
            "db1507d26: snapshot companion without entity refused");
        fee.SnapshotFromValueField = null;
        Check(!Throws(spec), "db1507d26: payload-free spec compiles");
    }

    private static void CrossEntityCycle()
    {
        var spec = ParseOk(PullJson, "db1507d26: cycle fixture");
        if (spec == null) return;
        // customers.stock aggregates sales.stock and vice versa:
        // circular SUMIFS across sheets, parser refuses.
        foreach (var pair in new[]
        {
            new[] { "customers", "sales" },
            new[] { "sales", "customers" }
        })
        {
            var entity = spec.Entities.First(e => e.Key == pair[0]);
            entity.Fields.Add(new DbField
            {
                Key = "stock", Label = "Stock " + pair[0],
                Type = "formula",
                AggregateSelfMatchField =
                    pair[0] == "customers" ? "name" : "customer",
                AggregateTerms = new List<AggregateTerm>
                {
                    new AggregateTerm
                    {
                        Entity = pair[1],
                        MatchField = pair[1] == "customers"
                            ? "name" : "customer",
                        ValueField = "stock", Sign = 1
                    }
                }
            });
        }
        Check(Throws(spec),
            "db1507d26: cross-entity aggregate cycle refused");
        spec.Entities.First(e => e.Key == "sales")
            .Fields.RemoveAll(f => f.Key == "stock");
        spec.Entities.First(e => e.Key == "customers")
            .Fields.First(f => f.Key == "stock")
            .AggregateTerms[0].ValueField = "rate";
        Check(!Throws(spec),
            "db1507d26: acyclic cross aggregate compiles");
    }

    private static DatabaseSpec LiveRateSpec(string name)
    {
        var spec = ParseOk(PullJson, name);
        if (spec == null) return null;
        var rate = F(spec, "sales", "rate");
        // Turn the snapshot into a live autoFrom pull (display).
        rate.SnapshotFromEntity = null;
        rate.SnapshotFromMatchField = null;
        rate.SnapshotFromValueField = null;
        rate.AutoFromEntity = "customers";
        rate.AutoFromMatchField = "name";
        rate.AutoFromValueField = "rate";
        var sales = spec.Entities.First(e => e.Key == "sales");
        sales.Fields.RemoveAll(f => f.IsSnapshotHelper);
        sales.Rows[0].Remove("rate");
        return spec;
    }

    private static void LiveMoneyFeedsTotals()
    {
        var spec = LiveRateSpec("db1507d26: live rate fixture");
        if (spec == null) return;
        Check(!Throws(spec),
            "db1507d26: live money display pull compiles");
        var rate = F(spec, "sales", "rate");
        rate.Total = true;
        Check(Throws(spec),
            "db1507d26: total on live money pull refused");
        rate.Total = false;
        var sales = spec.Entities.First(e => e.Key == "sales");
        sales.Fields.Add(new DbField
        {
            Key = "amount", Label = "Amount", Type = "formula",
            Formula = "{rate}*2"
        });
        Check(Throws(spec),
            "db1507d26: formula over live money pull refused");
        sales.Fields.RemoveAll(f => f.Key == "amount");
        spec.Summary = new DbSummary
        {
            Sheet = "Summary", Title = "Summary",
            Metrics = new List<DbMetric>
            {
                new DbMetric
                {
                    Label = "Rates", Entity = "sales",
                    Aggregate = "sum", Field = "rate"
                }
            }
        };
        Check(Throws(spec),
            "db1507d26: metric sum over live money pull refused");
        spec.Summary.Metrics[0].Aggregate = "count";
        spec.Summary.Metrics[0].Field = null;
        Check(!Throws(spec),
            "db1507d26: count beside live pull compiles");
    }

    private static void MetricPayload()
    {
        var spec = ParseOk(ItemsJson, "db1507d26: metric fixture");
        if (spec == null) return;
        var m = spec.Summary.Metrics[0];
        m.Field = "fee";
        Check(Throws(spec),
            "db1507d26: count with field payload refused");
        m.Field = null; m.Criteria = "Cash";
        Check(Throws(spec),
            "db1507d26: count with criteria payload refused");
        m.Criteria = null; m.SumField = "fee";
        Check(Throws(spec),
            "db1507d26: count with sumField payload refused");
        m.Aggregate = "sum"; m.Field = "fee"; m.SumField = null;
        m.Criteria = "Cash";
        Check(Throws(spec),
            "db1507d26: sum with criteria payload refused");
        m.Aggregate = "countif"; m.Field = "kind";
        m.Criteria = "Cash"; m.SumField = "fee";
        Check(Throws(spec),
            "db1507d26: countif with sumField payload refused");
        m.SumField = null; m.CriteriaBlank = true;
        Check(Throws(spec),
            "db1507d26: criteria and criteriaBlank both refused");
        m.CriteriaBlank = false;
        m.Criteria = "Cash\u202E";
        Check(Throws(spec),
            "db1507d26: unsafe criteria refused");
        m.Criteria = "Cash";
        spec.Summary.Title = new string('t', 121);
        Check(Throws(spec),
            "db1507d26: over-long summary title refused");
        spec.Summary.Title = "Summary";
        Check(!Throws(spec), "db1507d26: clean metric compiles");
    }

    private static void MixedDimensions()
    {
        var spec = ParseOk(ItemsJson, "db1507d26: currency fixture");
        if (spec == null) return;
        var items = spec.Entities[0];
        items.Fields.Add(new DbField
        {
            Key = "currency", Label = "Currency", Type = "choice",
            Choices = new List<string> { "افغانی", "دالر" }
        });
        items.Rows[0]["currency"] = "افغانی";
        var m = spec.Summary.Metrics[0];
        m.Aggregate = "sum"; m.Field = "fee";
        Check(Throws(spec),
            "db1507d26: plain sum mixing currencies refused");
        m.Aggregate = "sumif"; m.Field = "kind";
        m.Criteria = "Cash"; m.SumField = "fee";
        Check(Throws(spec),
            "db1507d26: sumif by kind mixing currencies refused");
        m.Field = "currency"; m.Criteria = "افغانی";
        Check(!Throws(spec),
            "db1507d26: sumif per currency compiles");

        var spec2 = ParseOk(ItemsJson, "db1507d26: unit fixture");
        if (spec2 == null) return;
        var items2 = spec2.Entities[0];
        items2.Fields.Add(new DbField
        {
            Key = "qty", Label = "Quantity", Type = "number"
        });
        items2.Fields.Add(new DbField
        {
            Key = "unit", Label = "Unit", Type = "choice",
            Choices = new List<string> { "کیلو", "کارتن" }
        });
        items2.Rows[0]["qty"] = 3;
        items2.Rows[0]["unit"] = "کیلو";
        var m2 = spec2.Summary.Metrics[0];
        m2.Aggregate = "sum"; m2.Field = "qty";
        Check(Throws(spec2),
            "db1507d26: plain sum mixing units refused");
        m2.Aggregate = "sumif"; m2.Field = "unit";
        m2.Criteria = "کیلو"; m2.SumField = "qty";
        Check(!Throws(spec2), "db1507d26: sumif per unit compiles");
    }

    private static void MatchTypeMismatch()
    {
        var spec = ParseOk(PullJson, "db1507d26: match fixture");
        if (spec == null) return;
        var customers = spec.Entities.First(e => e.Key == "customers");
        var stock = new DbField
        {
            Key = "stock", Label = "Stock", Type = "formula",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
            {
                new AggregateTerm
                {
                    Entity = "sales", MatchField = "customer",
                    ValueField = "rate", Sign = -1
                }
            }
        };
        customers.Fields.Add(stock);
        Check(!Throws(spec), "db1507d26: text-matched aggregate compiles");
        stock.AggregateSelfMatchField = "stock";
        Check(Throws(spec),
            "db1507d26: aggregate self-match on itself refused");
        stock.AggregateSelfMatchField = "name";
        stock.AggregateTerms[0].MatchField = "rate";
        Check(Throws(spec),
            "db1507d26: text key matched to money column refused");
        stock.AggregateTerms[0].MatchField = "customer";
        stock.AggregateTerms[0].AlsoMatchField = "rate";
        stock.AggregateTerms[0].AlsoSelfField = "name";
        Check(Throws(spec),
            "db1507d26: also text matched to money refused");
        stock.AggregateTerms[0].AlsoMatchField = null;
        stock.AggregateTerms[0].AlsoSelfField = "stock";
        Check(Throws(spec),
            "db1507d26: aggregate also-self on itself refused");
        stock.AggregateTerms[0].AlsoSelfField = null;
        Check(!Throws(spec), "db1507d26: restored aggregate compiles");
    }

    private static void AggregateValueSemantics()
    {
        var spec = ParseOk(PullJson, "db1507d26: agg value fixture");
        if (spec == null) return;
        var sales = spec.Entities.First(e => e.Key == "sales");
        sales.Fields.Add(new DbField
        {
            Key = "discount", Label = "Discount percent",
            Type = "number"
        });
        sales.Rows[0]["discount"] = 10;
        var customers = spec.Entities.First(e => e.Key == "customers");
        var stock = new DbField
        {
            Key = "stock", Label = "Stock", Type = "formula",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
            {
                new AggregateTerm
                {
                    Entity = "sales", MatchField = "customer",
                    ValueField = "discount", Sign = -1
                }
            }
        };
        customers.Fields.Add(stock);
        Check(Throws(spec),
            "db1507d26: aggregate summing percent refused");
        stock.AggregateTerms[0].ValueField = "rate";
        customers.Fields.Add(new DbField
        {
            Key = "opening", Label = "Opening percent",
            Type = "number"
        });
        customers.Rows[0]["opening"] = 5;
        stock.AggregateBaseField = "opening";
        Check(Throws(spec),
            "db1507d26: aggregate percent base refused");
        stock.AggregateBaseField = null;
        Check(!Throws(spec), "db1507d26: money aggregate compiles");

        // autoFrom pulling the catalogue id sequence as money.
        var live = LiveRateSpec("db1507d26: id pull fixture");
        if (live == null) return;
        var cust = live.Entities.First(e => e.Key == "customers");
        cust.Fields.Insert(0, new DbField
            { Key = "id", Label = "ID", Type = "id" });
        F(live, "sales", "rate").AutoFromValueField = "id";
        Check(Throws(live),
            "db1507d26: autoFrom pulling id refused");
    }

    private static void SampleAndIdentity()
    {
        var spec = ParseOk(ItemsJson, "db1507d26: sample fixture");
        if (spec == null) return;
        var items = spec.Entities[0];
        items.Rows[0]["name"] = "A\u202EB";
        Check(Throws(spec),
            "db1507d26: bidi-override sample text refused");
        items.Rows[0]["name"] = "A";
        items.Fields.Add(new DbField
        {
            Key = "family", Label = "نام‌خانوادگی", Type = "text"
        });
        items.Fields.Add(new DbField
        {
            Key = "family2", Label = "نام خانوادگی", Type = "text"
        });
        Check(Throws(spec),
            "db1507d26: folded duplicate labels refused");
        items.Fields.RemoveAll(f => f.Key.StartsWith("family"));
        // Pinned legal (db0707d26): Lists only collides when a
        // reference-lists sheet is actually created.
        items.Sheet = "Lists";
        Check(!Throws(spec),
            "db1507d26: entity sheet Lists without lists sheet compiles");
        items.Sheet = "Items";
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "تعداد‌کل", Entity = "items",
            Aggregate = "count"
        });
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "تعداد کل", Entity = "items",
            Aggregate = "count"
        });
        Check(Throws(spec),
            "db1507d26: folded duplicate metric labels refused");
        spec.Summary.Metrics.RemoveRange(1, 2);
        // sampleData=false strips rows (parser mirror), never
        // silently writes the samples the user turned off.
        spec.SampleData = false;
        bool stripped = false;
        try
        {
            var plan = DatabaseCompiler.Compile(spec);
            var create = plan.Stages.First(
                s => s.Tool == "create_data_table" &&
                     (string)s.Args["sheet"] == "Items");
            stripped = ((JArray)create.Args["rows"]).Count == 0;
        }
        catch (Exception) { stripped = false; }
        Check(stripped,
            "db1507d26: sampleData false strips sample rows");
    }

    private static void PersianDateAndPurity()
    {
        var spec = ParseOk(ItemsJson, "db1507d26: fa date fixture");
        if (spec == null) return;
        spec.Language = "fa";
        var items = spec.Entities[0];
        items.Fields.Add(new DbField
        {
            Key = "day", Label = "تاریخ", Type = "date"
        });
        Check(Throws(spec),
            "db1507d26: Persian Gregorian date unlabelled refused");
        items.Fields.First(f => f.Key == "day").Label =
            "تاریخ میلادی";
        Check(!Throws(spec),
            "db1507d26: labelled میلادی date compiles");
        spec.Language = "en";
        items.Fields.Add(new DbField
        {
            Key = "purity", Label = "Purity", Type = "number"
        });
        items.Fields.Add(new DbField
        {
            Key = "amount", Label = "Amount", Type = "formula",
            Formula = "{fee}*{purity}"
        });
        Check(Throws(spec),
            "db1507d26: formula multiplying by purity refused");
        items.Fields.First(f => f.Key == "amount").Formula =
            "{fee}-{paid}";
        Check(!Throws(spec), "db1507d26: plain formula compiles");
    }
}
