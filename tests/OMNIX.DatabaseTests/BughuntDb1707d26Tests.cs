using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db1707d26: backlog dimensionless multiplicative operand
// ({afn}-{usd}*{one} compiled: any product was treated as a
// conversion). A dimensionless factor/percent scaler preserves
// the dimension; only a conversion-labelled dimensionless field
// (rate/exchange/نرخ تبادله) or an explicit per-unit factor
// (فی/per) changes it. Fresh siblings: percent-scaled product,
// quotient by dimensionless, same-dimension ratio, inverse and
// squared/compound products added to plain money/quantity.
internal static class BughuntDb1707d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        DimensionAlgebra();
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
        "{\"key\":\"usd\",\"label\":\"Fee (دالر)\",\"type\":\"money\"}," +
        "{\"key\":\"usd2\",\"label\":\"Paid (دالر)\",\"type\":\"money\"}," +
        "{\"key\":\"one\",\"label\":\"Factor\",\"type\":\"number\"}," +
        "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}," +
        "{\"key\":\"rate\",\"label\":\"Rate\",\"type\":\"number\"}," +
        "{\"key\":\"exchange_rate\",\"label\":\"Exchange rate\",\"type\":\"number\"}," +
        "{\"key\":\"kg\",\"label\":\"Qty (کیلو)\",\"type\":\"number\"}," +
        "{\"key\":\"kg2\",\"label\":\"Sold (کیلو)\",\"type\":\"number\"}," +
        "{\"key\":\"carton\",\"label\":\"Qty (کارتن)\",\"type\":\"number\"}," +
        "{\"key\":\"per_carton\",\"label\":\"Kg per carton (کیلو)\",\"type\":\"number\"}," +
        "{\"key\":\"pct\",\"label\":\"Discount (%)\",\"type\":\"number\"}]," +
        "\"rows\":[{\"name\":\"A\",\"afn\":100,\"usd\":5,\"usd2\":2," +
        "\"one\":1,\"qty\":3,\"rate\":70,\"exchange_rate\":70," +
        "\"kg\":10,\"kg2\":3,\"carton\":2,\"per_carton\":12," +
        "\"pct\":0.05}]}]}";

    private static void DimensionAlgebra()
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(ItemsJson, out errors);
        Check(spec != null, "db1707d26: items fixture",
            string.Join("; ", errors));
        if (spec == null) return;
        var balance = new DbField
        {
            Key = "balance", Label = "Balance", Type = "formula"
        };
        spec.Entities[0].Fields.Add(balance);
        Action<string, bool, string> t = (formula, refused, name) =>
        {
            balance.Formula = formula;
            Check(Throws(spec) == refused, "db1707d26: " + name);
        };

        // Backlog: dimensionless factor is not a conversion.
        t("{afn}-{usd}*{one}", true, "{afn}-{usd}*{one} refused");
        t("{usd}-{usd2}*{one}", false, "same-currency scaled compiles");
        t("{afn}-{usd}*{qty}", true, "{afn}-{usd}*{qty} refused");
        t("{afn}-{usd}/{one}", true, "{afn}-{usd}/{one} refused");
        t("{kg}-{carton}*{one}", true, "{kg}-{carton}*{one} refused");
        // Percent scaler preserves dimension. Percent fields
        // hold a fraction (0.05 = 5%, db1937), so no /100 here:
        // that shape is refused as a 100x shrink, not judged
        // as a dimension mix.
        t("{afn}-{usd}*{pct}", true,
            "{afn}-{usd}*{pct} refused");
        t("{usd}-{usd}*{pct}", false,
            "percent discount same currency compiles");
        // Ratio / inverse / squared / compound are not money.
        t("{afn}+{usd}/{usd2}", true, "money + ratio refused");
        t("{usd}/{usd2}+{kg}/{kg2}", false, "ratio + ratio compiles");
        t("{afn}+{one}/{usd}", true, "money + inverse refused");
        t("{afn}+{usd}*{usd2}", true, "money + squared refused");
        t("{kg}+{kg}*{carton}", true, "kg + compound refused");
        t("{kg}-{kg2}/{one}", false, "same-unit quotient compiles");
        // Conversions stay legal.
        t("{afn}-{usd}*{rate}", false, "rate conversion compiles");
        t("{afn}-{usd}*{exchange_rate}", false,
            "exchange-rate conversion compiles");
        t("{usd}-{afn}/{rate}", false, "divide-by-rate compiles");
        t("{kg}-{carton}*{per_carton}", false,
            "per-carton conversion compiles");

        // Parser mirror for the backlog shape.
        string json = ItemsJson.Replace("}],\"rows\":",
            "},{\"key\":\"balance\",\"label\":\"Balance\"," +
            "\"type\":\"formula\",\"formula\":\"{afn}-{usd}*{one}\"}]," +
            "\"rows\":");
        var parsed = DatabaseSpecParser.Parse(json, out errors);
        Check(parsed == null,
            "db1707d26: parser refuses {afn}-{usd}*{one}",
            string.Join("; ", errors));
    }
}
