using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1537d26: next semantic-mirror siblings for programmatic specs.
// Parser refuses mixed-currency/unit aggregates, snapshot/pull
// currency relabelling, one-currency headings on mixed sheets,
// non-Afghan Dari terms and malformed choice lists; compiler let
// them compile to totals that add افغانی+دالر / کیلو+کارتن.
internal static class BughuntDb1537d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        AggregateDimensions();
        SnapshotAndPullCurrency();
        Headings();
        ForbiddenDari();
        ChoiceShape();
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

    private const string MovesJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
        "{\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
        "\"fields\":[{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"opening\",\"label\":\"Opening\",\"type\":\"number\"}]," +
        "\"rows\":[{\"name\":\"Rice\",\"opening\":10}]}," +
        "{\"key\":\"moves\",\"sheet\":\"Moves\",\"title\":\"Moves\"," +
        "\"fields\":[{\"key\":\"item\",\"label\":\"Item\",\"type\":\"text\"}," +
        "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}," +
        "{\"key\":\"amount\",\"label\":\"Amount\",\"type\":\"money\"}," +
        "{\"key\":\"currency\",\"label\":\"Currency\",\"type\":\"choice\"," +
        "\"choices\":[\"افغانی\",\"دالر\"]}," +
        "{\"key\":\"unit\",\"label\":\"Unit\",\"type\":\"choice\"," +
        "\"choices\":[\"کیلو\",\"کارتن\"]}]," +
        "\"rows\":[{\"item\":\"Rice\",\"qty\":2,\"amount\":100," +
        "\"currency\":\"افغانی\",\"unit\":\"کیلو\"}]}]}";

    private const string PullJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
        "{\"key\":\"products\",\"sheet\":\"Products\"," +
        "\"title\":\"Products\",\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"rate\",\"label\":\"Rate (دالر)\",\"type\":\"money\"}]," +
        "\"rows\":[{\"name\":\"Rice\",\"rate\":50}]}," +
        "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\"," +
        "\"fields\":[{\"key\":\"product\",\"label\":\"Product\"," +
        "\"type\":\"lookup\",\"lookup\":{\"entity\":\"products\"," +
        "\"field\":\"name\"}},{\"key\":\"price\",\"label\":\"Price\"," +
        "\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"products\"," +
        "\"matchField\":\"name\",\"valueField\":\"rate\"}}]," +
        "\"rows\":[{\"product\":\"Rice\"}]}]}";

    private const string ItemsJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
        "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
        "\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"fee\",\"label\":\"Fee\",\"type\":\"money\"}," +
        "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}," +
        "{\"key\":\"kind\",\"label\":\"Kind\",\"type\":\"choice\"," +
        "\"choices\":[\"Cash\",\"Card\"]}]," +
        "\"rows\":[{\"name\":\"A\",\"fee\":100,\"qty\":2," +
        "\"kind\":\"Cash\"}]}]," +
        "\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
        "\"metrics\":[{\"label\":\"Count\",\"entity\":\"items\"," +
        "\"aggregate\":\"count\"}]}}";

    private static DbEntity E(DatabaseSpec s, string k)
    { return s.Entities.First(x => x.Key == k); }

    private static DbField F(DatabaseSpec s, string e, string k)
    { return E(s, e).Fields.First(f => f.Key == k); }

    private static DbField Aggregate(string valueField)
    {
        return new DbField
        {
            Key = "balance", Label = "Balance", Type = "formula",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
            {
                new AggregateTerm
                {
                    Entity = "moves", MatchField = "item",
                    ValueField = valueField, Sign = 1
                }
            }
        };
    }

    private static void AggregateDimensions()
    {
        var spec = ParseOk(MovesJson, "db1537d26: moves fixture");
        if (spec == null) return;
        Check(!Throws(spec), "db1537d26: moves fixture compiles");

        // Money from a mixed افغانی/دالر movement sheet, no
        // currency dimension matched: one balance adds both.
        E(spec, "items").Fields.Add(Aggregate("amount"));
        Check(Throws(spec),
            "db1537d26: aggregate mixed-currency money refused");
        // Matching the currency dimension is the legitimate
        // per-currency aggregate.
        E(spec, "items").Fields.Add(new DbField
        {
            Key = "currency", Label = "Currency", Type = "choice",
            Choices = new List<string> { "افغانی", "دالر" }
        });
        var term = E(spec, "items").Fields
            .First(f => f.Key == "balance").AggregateTerms[0];
        term.AlsoMatchField = "currency";
        term.AlsoSelfField = "currency";
        Check(!Throws(spec),
            "db1537d26: per-currency aggregate compiles");

        // Quantity from a mixed کیلو/کارتن sheet, no unit dimension.
        spec = ParseOk(MovesJson, "db1537d26: moves fixture 2");
        if (spec == null) return;
        E(spec, "items").Fields.Add(Aggregate("qty"));
        Check(Throws(spec),
            "db1537d26: aggregate mixed-unit quantity refused");
        E(spec, "items").Fields.Add(new DbField
        {
            Key = "unit", Label = "Unit", Type = "choice",
            Choices = new List<string> { "کیلو", "کارتن" }
        });
        term = E(spec, "items").Fields
            .First(f => f.Key == "balance").AggregateTerms[0];
        term.AlsoMatchField = "unit";
        term.AlsoSelfField = "unit";
        Check(!Throws(spec),
            "db1537d26: per-unit aggregate compiles");

        // Cross-sheet headings: AFN opening base minus USD term
        // value, neither sheet itself mixed.
        spec = ParseOk(MovesJson, "db1537d26: moves fixture 3");
        if (spec == null) return;
        E(spec, "moves").Fields.RemoveAll(
            f => f.Key == "currency" || f.Key == "unit");
        foreach (var row in E(spec, "moves").Rows)
        { row.Remove("currency"); row.Remove("unit"); }
        F(spec, "items", "opening").Label = "Opening (افغانی)";
        F(spec, "moves", "amount").Label = "Amount (دالر)";
        var agg = Aggregate("amount");
        agg.AggregateBaseField = "opening";
        E(spec, "items").Fields.Add(agg);
        Check(Throws(spec),
            "db1537d26: aggregate AFN base + USD term refused");
        F(spec, "moves", "amount").Label = "Amount (افغانی)";
        Check(!Throws(spec),
            "db1537d26: same-currency aggregate compiles");

        // Identical term twice double-counts every movement;
        // more than four terms is past the parser cap.
        spec = ParseOk(MovesJson, "db1537d26: moves fixture 4");
        if (spec == null) return;
        E(spec, "moves").Fields.RemoveAll(
            f => f.Key == "currency" || f.Key == "unit");
        foreach (var row in E(spec, "moves").Rows)
        { row.Remove("currency"); row.Remove("unit"); }
        agg = Aggregate("qty");
        agg.AggregateTerms.Add(new AggregateTerm
        {
            Entity = "moves", MatchField = "item",
            ValueField = "qty", Sign = 1
        });
        E(spec, "items").Fields.Add(agg);
        Check(Throws(spec),
            "db1537d26: duplicate aggregate term refused");
        agg.AggregateTerms.RemoveAt(1);
        for (int i = 2; i <= 5; i++)
        {
            E(spec, "moves").Fields.Add(new DbField
            {
                Key = "qty" + i, Label = "Qty " + i, Type = "number"
            });
            agg.AggregateTerms.Add(new AggregateTerm
            {
                Entity = "moves", MatchField = "item",
                ValueField = "qty" + i, Sign = 1
            });
        }
        Check(Throws(spec),
            "db1537d26: five aggregate terms refused");
        agg.AggregateTerms.RemoveAt(4);
        Check(!Throws(spec),
            "db1537d26: four distinct terms compile");
    }

    private static void SnapshotAndPullCurrency()
    {
        var spec = ParseOk(PullJson, "db1537d26: pull fixture");
        if (spec == null) return;
        Check(!Throws(spec), "db1537d26: pull fixture compiles");

        // Snapshot rate labelled افغانی pulling a دالر catalogue
        // price relabels the amount.
        F(spec, "sales", "price").Label = "Price (افغانی)";
        Check(Throws(spec),
            "db1537d26: snapshot pull currency mismatch refused");
        F(spec, "sales", "price").Label = "Price (دالر)";
        Check(!Throws(spec),
            "db1537d26: snapshot same currency compiles");

        // Live autoFrom pull, same relabelling.
        spec = ParseOk(PullJson, "db1537d26: pull fixture 2");
        if (spec == null) return;
        E(spec, "sales").Fields.Add(new DbField
        {
            Key = "live_rate", Label = "Live rate (افغانی)",
            Type = "money", AutoFromEntity = "products",
            AutoFromMatchField = "name",
            AutoFromValueField = "rate"
        });
        Check(Throws(spec),
            "db1537d26: autoFrom pull currency mismatch refused");

        // One catalogue price cannot default rows in two
        // currencies (own sheet mixes), nor carry a mixed
        // catalogue's two currencies.
        spec = ParseOk(PullJson, "db1537d26: pull fixture 3");
        if (spec == null) return;
        E(spec, "sales").Fields.Add(new DbField
        {
            Key = "currency", Label = "Currency", Type = "choice",
            Choices = new List<string> { "افغانی", "دالر" }
        });
        Check(Throws(spec),
            "db1537d26: snapshot into mixed-currency sheet refused");

        spec = ParseOk(PullJson, "db1537d26: pull fixture 4");
        if (spec == null) return;
        E(spec, "products").Fields.Add(new DbField
        {
            Key = "currency", Label = "Currency", Type = "choice",
            Choices = new List<string> { "افغانی", "دالر" }
        });
        Check(Throws(spec),
            "db1537d26: snapshot from mixed catalogue refused");
    }

    private static void Headings()
    {
        // Money heading naming only افغانی on a sheet that also
        // takes دالر rows mislabels every دالر amount.
        var spec = ParseOk(ItemsJson, "db1537d26: items fixture");
        if (spec == null) return;
        E(spec, "items").Fields.Add(new DbField
        {
            Key = "currency", Label = "Currency", Type = "choice",
            Choices = new List<string> { "افغانی", "دالر" }
        });
        F(spec, "items", "fee").Label = "Fee (افغانی)";
        Check(Throws(spec),
            "db1537d26: one-currency heading on mixed sheet refused");
        F(spec, "items", "fee").Label = "Fee (افغانی/دالر)";
        Check(!Throws(spec),
            "db1537d26: both-currencies heading compiles");

        // Total over a لیتر/کیلو heading with no unit column
        // adds litres and kilos in one SUM.
        spec = ParseOk(ItemsJson, "db1537d26: items fixture 2");
        if (spec == null) return;
        var qty = F(spec, "items", "qty");
        qty.Label = "Qty (لیتر/کیلو)";
        qty.Total = true;
        Check(Throws(spec),
            "db1537d26: mixed-unit total heading refused");
        E(spec, "items").Fields.Add(new DbField
        {
            Key = "unit", Label = "Unit", Type = "choice",
            Choices = new List<string> { "لیتر", "کیلو" }
        });
        Check(!Throws(spec),
            "db1537d26: mixed-unit total with unit column compiles");
    }

    private static void ForbiddenDari()
    {
        var spec = ParseOk(ItemsJson, "db1537d26: dari fixture");
        if (spec == null) return;
        F(spec, "items", "name").Label = "نام خانوادگی";
        Check(Throws(spec),
            "db1537d26: forbidden Dari label refused");
        F(spec, "items", "name").Label = "تخلص";
        Check(!Throws(spec), "db1537d26: Afghan Dari label compiles");

        spec = ParseOk(ItemsJson, "db1537d26: dari fixture 2");
        if (spec == null) return;
        spec.Title = "بیمارستان";
        Check(Throws(spec),
            "db1537d26: forbidden Dari spec title refused");

        spec = ParseOk(ItemsJson, "db1537d26: dari fixture 3");
        if (spec == null) return;
        E(spec, "items").Sheet = "داروخانه";
        Check(Throws(spec),
            "db1537d26: forbidden Dari sheet name refused");

        spec = ParseOk(ItemsJson, "db1537d26: dari fixture 4");
        if (spec == null) return;
        F(spec, "items", "kind").Choices.Add("خودرو");
        Check(Throws(spec),
            "db1537d26: forbidden Dari choice refused");

        spec = ParseOk(ItemsJson, "db1537d26: dari fixture 5");
        if (spec == null) return;
        spec.Summary.Metrics[0].Label = "دانشگاه";
        Check(Throws(spec),
            "db1537d26: forbidden Dari metric label refused");
    }

    private static void ChoiceShape()
    {
        var spec = ParseOk(ItemsJson, "db1537d26: choice fixture");
        if (spec == null) return;
        F(spec, "items", "kind").Choices =
            new List<string> { "Cash" };
        Check(Throws(spec),
            "db1537d26: single-choice drop-down refused");

        spec = ParseOk(ItemsJson, "db1537d26: choice fixture 2");
        if (spec == null) return;
        F(spec, "items", "kind").Choices = Enumerable.Range(0, 61)
            .Select(i => "Kind " + i).ToList();
        E(spec, "items").Rows[0]["kind"] = "Kind 0";
        Check(Throws(spec),
            "db1537d26: 61 choices refused");

        spec = ParseOk(ItemsJson, "db1537d26: choice fixture 3");
        if (spec == null) return;
        string longChoice = new string('x', 81);
        F(spec, "items", "kind").Choices =
            new List<string> { "Cash", longChoice };
        Check(Throws(spec),
            "db1537d26: 81-char choice refused");
        F(spec, "items", "kind").Choices =
            new List<string> { "Cash", "Card" };
        Check(!Throws(spec), "db1537d26: plain choices compile");
    }
}
