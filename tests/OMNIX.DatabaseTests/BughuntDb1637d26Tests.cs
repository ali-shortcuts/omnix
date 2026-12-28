using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db1637d26: backlog (1) same-row formula currency/unit mixing
// ({afn}-{usd} added currencies in one row; conversion via a rate
// field stays legal), (2) excludeValues caps (parser 16, compiler
// none; duplicates/over-long/unsafe values), (3) internal
// composition never emitting >60 choices or forbidden Dari terms
// (choices/snapshot/sample surfaces were uncovered). Fresh sibling:
// summary metric label relabelling the summed currency/unit.
internal static class BughuntDb1637d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        FormulaDimensions();
        ExcludeCaps();
        CompositionCatalogue();
        MetricRelabel();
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
        catch (Exception ex)
        {
            Console.WriteLine("  (throws: " + ex.Message + ")");
            return ex is ArgumentException;
        }
    }

    private const string ItemsJson =
        "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
        "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\"," +
        "\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
        "{\"key\":\"afn\",\"label\":\"Fee (افغانی)\",\"type\":\"money\"}," +
        "{\"key\":\"afn2\",\"label\":\"Paid (افغانی)\",\"type\":\"money\"}," +
        "{\"key\":\"usd\",\"label\":\"Fee (دالر)\",\"type\":\"money\"}," +
        "{\"key\":\"usd2\",\"label\":\"Paid (دالر)\",\"type\":\"money\"}," +
        "{\"key\":\"rate\",\"label\":\"Rate\",\"type\":\"number\"}," +
        "{\"key\":\"kg\",\"label\":\"Qty (کیلو)\",\"type\":\"number\"}," +
        "{\"key\":\"kg2\",\"label\":\"Sold (کیلو)\",\"type\":\"number\"}," +
        "{\"key\":\"carton\",\"label\":\"Qty (کارتن)\",\"type\":\"number\"}," +
        "{\"key\":\"pct\",\"label\":\"Discount (%)\",\"type\":\"number\"}," +
        "{\"key\":\"pct2\",\"label\":\"Tax (%)\",\"type\":\"number\"}]," +
        "\"rows\":[{\"name\":\"A\",\"afn\":100,\"afn2\":40,\"usd\":5," +
        "\"usd2\":2,\"rate\":70,\"kg\":10,\"kg2\":3,\"carton\":2," +
        "\"pct\":5,\"pct2\":2}]}]}";

    private static DbEntity E(DatabaseSpec s, string k)
    { return s.Entities.First(x => x.Key == k); }

    private static void FormulaDimensions()
    {
        var spec = ParseOk(ItemsJson, "db1637d26: items fixture");
        if (spec == null) return;
        var balance = new DbField
        {
            Key = "balance", Label = "Balance", Type = "formula",
            Formula = "{afn}-{usd}"
        };
        E(spec, "items").Fields.Add(balance);
        Check(Throws(spec),
            "db1637d26: formula {afn}-{usd} refused");
        balance.Formula = "{afn}-{afn2}";
        Check(!Throws(spec),
            "db1637d26: same-currency formula compiles");
        // Explicit conversion through a rate field is legitimate.
        balance.Formula = "{afn}-{usd}*{rate}";
        Check(!Throws(spec),
            "db1637d26: converted {usd}*{rate} formula compiles");
        // Constant scaling is not a conversion.
        balance.Formula = "{afn}-{usd}*2";
        Check(Throws(spec),
            "db1637d26: constant-scaled {usd}*2 still refused");
        // Nested mixing inside a product is still mixing.
        balance.Formula = "({afn}-{usd})*{rate}";
        Check(Throws(spec),
            "db1637d26: nested ({afn}-{usd}) refused");
        balance.Formula = "{kg}-{carton}";
        Check(Throws(spec),
            "db1637d26: formula {kg}-{carton} refused");
        balance.Formula = "{kg}-{kg2}";
        Check(!Throws(spec),
            "db1637d26: same-unit formula compiles");
        balance.Formula = "{afn}-{pct}";
        Check(Throws(spec),
            "db1637d26: formula money-percent refused");
        balance.Formula = "{pct}+{pct2}";
        Check(!Throws(spec),
            "db1637d26: percent+percent formula compiles");
        // Chained: bare-labelled USD subtotal minus AFN.
        E(spec, "items").Fields.Add(new DbField
        {
            Key = "subtotal", Label = "Subtotal", Type = "formula",
            Formula = "{usd}-{usd2}"
        });
        balance.Formula = "{afn}-{subtotal}";
        Check(Throws(spec),
            "db1637d26: chained USD subtotal - AFN refused");
        balance.Formula = "{usd}-{subtotal}";
        Check(!Throws(spec),
            "db1637d26: chained same-currency compiles");

        // Parser mirror: the JSON path refuses it too.
        string json = ItemsJson.Replace("}],\"rows\":",
            "},{\"key\":\"balance\",\"label\":\"Balance\"," +
            "\"type\":\"formula\",\"formula\":\"{afn}-{usd}\"}]," +
            "\"rows\":");
        List<string> errors;
        var parsed = DatabaseSpecParser.Parse(json, out errors);
        Check(parsed == null,
            "db1637d26: parser refuses {afn}-{usd}",
            string.Join("; ", errors));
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
        "{\"key\":\"status\",\"label\":\"Status\",\"type\":\"choice\"," +
        "\"choices\":[\"لغو\",\"تکمیل\"]}]," +
        "\"rows\":[{\"item\":\"Rice\",\"qty\":2,\"status\":\"تکمیل\"}]}]}";

    private static AggregateTerm Term(string[] exclude)
    {
        return new AggregateTerm
        {
            Entity = "moves", MatchField = "item",
            ValueField = "qty", Sign = 1,
            ExcludeField = "status", ExcludeValues = exclude
        };
    }

    private static void ExcludeCaps()
    {
        var spec = ParseOk(MovesJson, "db1637d26: moves fixture");
        if (spec == null) return;
        var balance = new DbField
        {
            Key = "balance", Label = "Balance", Type = "formula",
            AggregateSelfMatchField = "name",
            AggregateTerms = new List<AggregateTerm>
                { Term(new[] { "لغو" }) }
        };
        E(spec, "items").Fields.Add(balance);
        Check(!Throws(spec), "db1637d26: exclude fixture compiles");

        // 17 exclusions: parser caps at 16, compiler had no cap.
        var status = E(spec, "moves").Fields
            .First(f => f.Key == "status");
        status.Choices = Enumerable.Range(0, 17)
            .Select(i => "S" + i).ToList();
        E(spec, "moves").Rows[0]["status"] = "S0";
        balance.AggregateTerms[0] = Term(
            Enumerable.Range(0, 17).Select(i => "S" + i).ToArray());
        Check(Throws(spec),
            "db1637d26: 17 excludeValues refused");
        balance.AggregateTerms[0] = Term(
            Enumerable.Range(0, 16).Select(i => "S" + i).ToArray());
        Check(!Throws(spec),
            "db1637d26: 16 excludeValues compile");

        // Duplicate exclusion is dead weight hiding a typo'd
        // second value the author meant to exclude.
        status.Choices = new List<string> { "لغو", "تکمیل" };
        E(spec, "moves").Rows[0]["status"] = "تکمیل";
        balance.AggregateTerms[0] = Term(new[] { "لغو", "لغو" });
        Check(Throws(spec),
            "db1637d26: duplicate excludeValues refused");

        // Over-long / unsafe values can never match a cell
        // (Excel criteria limit) yet excluded nothing silently.
        status.Type = "text";
        status.Choices = null;
        balance.AggregateTerms[0] = Term(
            new[] { new string('x', 256) });
        Check(Throws(spec),
            "db1637d26: 256-char excludeValue refused");
        balance.AggregateTerms[0] = Term(
            new[] { "لغو\u202e" });
        Check(Throws(spec),
            "db1637d26: bidi-override excludeValue refused");
        balance.AggregateTerms[0] = Term(new[] { "لغو" });
        Check(!Throws(spec),
            "db1637d26: plain excludeValue compiles");

        // Parser mirror for duplicates.
        string json = MovesJson.Replace(
            "{\"key\":\"opening\",\"label\":\"Opening\",\"type\":\"number\"}",
            "{\"key\":\"opening\",\"label\":\"Opening\",\"type\":\"number\"}," +
            "{\"key\":\"balance\",\"label\":\"Balance\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"name\",\"terms\":[{" +
            "\"entity\":\"moves\",\"matchField\":\"item\"," +
            "\"valueField\":\"qty\",\"sign\":1," +
            "\"excludeField\":\"status\"," +
            "\"excludeValues\":[\"لغو\",\"لغو\"]}]}}");
        List<string> errors;
        var parsed = DatabaseSpecParser.Parse(json, out errors);
        Check(parsed == null,
            "db1637d26: parser refuses duplicate excludeValues",
            string.Join("; ", errors));
    }

    private static void CompositionCatalogue()
    {
        // Every internal primitive, both languages: choice shape
        // 2-60 x 1-80 distinct, and no forbidden non-Afghan Dari
        // term on any emitted surface (title/sheet/labels/choices/
        // snapshot helper labels/sample values).
        var bad = new List<string>();
        int fields = 0;
        foreach (var p in CompositionPrimitives.All)
        {
            var texts = new List<string>
                { p.TitleFa, p.SheetFa, p.TitleEn, p.SheetEn };
            foreach (var f in p.Fields)
            {
                fields++;
                texts.Add(f.LabelFa); texts.Add(f.LabelEn);
                texts.Add(f.SnapshotCurrentLabelFa);
                texts.Add(f.SnapshotCurrentLabelEn);
                foreach (bool fa in new[] { true, false })
                {
                    var dbField = f.ToDbField(fa);
                    if (dbField.Type != "choice") continue;
                    var choices = dbField.Choices;
                    if (choices == null || choices.Count < 2 ||
                        choices.Count > 60)
                        bad.Add(p.Id + "." + f.Key + " count=" +
                            (choices == null ? 0 : choices.Count));
                    else if (choices.Any(c =>
                                 string.IsNullOrWhiteSpace(c) ||
                                 c.Length > 80) ||
                             choices.Distinct(
                                 StringComparer.OrdinalIgnoreCase)
                                 .Count() != choices.Count)
                        bad.Add(p.Id + "." + f.Key + " shape");
                    if (choices != null) texts.AddRange(choices);
                }
            }
            if (p.Sample != null)
                texts.AddRange(p.Sample.Values
                    .OfType<string>());
            foreach (string text in texts)
            {
                string replacement;
                string forbidden = AfghanIntent.ForbiddenTermIn(
                    text, out replacement);
                if (forbidden != null)
                    bad.Add(p.Id + " forbidden " + forbidden +
                            " in \"" + text + "\"");
            }
        }
        Check(CompositionPrimitives.All.Length >= 100 && fields > 0,
            "db1637d26: composition catalogue scanned (" +
            CompositionPrimitives.All.Length + " primitives, " +
            fields + " fields)");
        Check(bad.Count == 0,
            "db1637d26: composition choices/Dari clean",
            string.Join("; ", bad.Take(8)));

        // Every shipped template loads and compiles (compiler now
        // refuses >60 choices and forbidden Dari terms, so a
        // compile pass proves the emitted spec is clean).
        foreach (string name in DatabaseTemplates.Names)
        {
            List<string> errors;
            var spec = DatabaseTemplates.Load(
                name, new JObject(), out errors);
            Check(spec != null && !Throws(spec),
                "db1637d26: template compiles clean: " + name,
                string.Join("; ", errors));
        }
    }

    private static void MetricRelabel()
    {
        var spec = ParseOk(ItemsJson, "db1637d26: metric fixture");
        if (spec == null) return;
        spec.Summary = new DbSummary
        {
            Sheet = "Summary", Title = "Summary",
            Metrics = new List<DbMetric>
            {
                new DbMetric
                {
                    Label = "Total (افغانی)", Entity = "items",
                    Field = "usd", Aggregate = "sum"
                }
            }
        };
        Check(Throws(spec),
            "db1637d26: AFN metric over USD field refused");
        spec.Summary.Metrics[0].Label = "Total (دالر)";
        Check(!Throws(spec),
            "db1637d26: USD metric over USD field compiles");
        spec.Summary.Metrics[0].Label = "Qty (کیلو)";
        spec.Summary.Metrics[0].Field = "carton";
        Check(Throws(spec),
            "db1637d26: kg metric over carton field refused");
        spec.Summary.Metrics[0].Label = "Qty (کارتن)";
        Check(!Throws(spec),
            "db1637d26: carton metric over carton compiles");

        // Sumif split by currency but labelled the other one.
        spec = ParseOk(ItemsJson, "db1637d26: metric fixture 2");
        if (spec == null) return;
        // Bare money headings: a one-currency heading on the
        // mixed sheet is itself refused (db1537d26).
        int labelIndex = 0;
        foreach (var f in E(spec, "items").Fields)
            f.Label = f.Label.Replace(" (افغانی)",
                    " " + (++labelIndex))
                .Replace(" (دالر)", " " + (++labelIndex));
        E(spec, "items").Fields.Add(new DbField
        {
            Key = "currency", Label = "Currency", Type = "choice",
            Choices = new List<string> { "افغانی", "دالر" }
        });
        E(spec, "items").Fields.Add(new DbField
        {
            Key = "amount", Label = "Amount", Type = "money"
        });
        spec.Summary = new DbSummary
        {
            Sheet = "Summary", Title = "Summary",
            Metrics = new List<DbMetric>
            {
                new DbMetric
                {
                    Label = "Total (افغانی)", Entity = "items",
                    Field = "currency", Criteria = "دالر",
                    SumField = "amount", Aggregate = "sumif"
                }
            }
        };
        Check(Throws(spec),
            "db1637d26: AFN-labelled sumif over دالر refused");
        spec.Summary.Metrics[0].Criteria = "افغانی";
        Check(!Throws(spec),
            "db1637d26: matching sumif metric compiles");

        // Parser mirror.
        string json = ItemsJson.Substring(0, ItemsJson.Length - 1) +
            ",\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
            "\"metrics\":[{\"label\":\"Total (افغانی)\"," +
            "\"entity\":\"items\",\"field\":\"usd\"," +
            "\"aggregate\":\"sum\"}]}}";
        List<string> errors;
        var parsed = DatabaseSpecParser.Parse(json, out errors);
        Check(parsed == null,
            "db1637d26: parser refuses AFN metric over USD",
            string.Join("; ", errors));
    }
}
