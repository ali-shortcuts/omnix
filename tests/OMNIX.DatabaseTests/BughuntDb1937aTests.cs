using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Database-lane bug-hunt regressions (base a086dab): currency-labelled
// number fields wore percent/integer formats, typed fields got no Excel
// data validation, summary count anchored on an optional first text
// field, and aggregate money chains deeper than 4 stayed unresolved.
internal static class BughuntDb1937aTests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        MoneyFormats();
        TypedValidationAndCount();
        DeepAggregateChain();
    }

    private static void MoneyFormats()
    {
        var fa = new DatabaseSpec { Language = "fa" };
        var en = new DatabaseSpec { Language = "en" };
        Check(DesignSystem.NumberFormatFor(en, new DbField
            { Key = "amount", Label = "Amount with 10% discount (USD)",
              Type = "number" }) == DesignSystem.MoneyFormatUsdEn,
            "db1937a money: number amount+10% discount USD keeps USD cents, not percent");
        Check(DesignSystem.NumberFormatFor(fa, new DbField
            { Key = "amount", Label = "مبلغ با 10% تخفیف", Type = "number" })
            == DesignSystem.MoneyFormatFa,
            "db1937a money: number مبلغ با تخفیف wears AFN, not percent");
        Check(DesignSystem.NumberFormatFor(en, new DbField
            { Key = "price_pkr", Label = "Price (PKR)", Type = "number" })
            == DesignSystem.MoneyFormatPkrEn,
            "db1937a money: number PKR price wears PKR format");
        // Already fixed at base, pinned: money/formula currency wins.
        Check(DesignSystem.NumberFormatFor(en, new DbField
            { Key = "amount_usd", Label = "Amount (USD)", Type = "money" })
            == DesignSystem.MoneyFormatUsdEn,
            "db1937a money: money USD column already wore USD format at base");
        Check(DesignSystem.NumberFormatFor(en, new DbField
            { Key = "net", Label = "Amount after 10% discount",
              Type = "formula", Formula = "{a}*0.9" })
            == DesignSystem.MoneyFormatEn,
            "db1937a money: formula amount after 10% discount already AFN at base");
        Check(DesignSystem.NumberFormatFor(en, new DbField
            { Key = "discount_pct", Label = "Discount %", Type = "number" })
            == DesignSystem.PercentFormat,
            "db1937a money: true percent field still percent");
    }

    private static void TypedValidationAndCount()
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"t\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"note\",\"label\":\"Note\",\"type\":\"text\"}," +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"Amount (AFN)\",\"type\":\"money\",\"required\":true}," +
            "{\"key\":\"when\",\"label\":\"Date\",\"type\":\"date\"}]," +
            "\"rows\":[{\"name\":\"Ahmad\",\"amount\":100}]}]}", out errors);
        Check(spec != null, "db1937a validation: spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        Func<string, string> capability = id =>
        {
            var stage = plan.Stages.FirstOrDefault(s => s.Id == id);
            return stage == null ? "" : (string)stage.Args["capability"] ?? "";
        };
        Check(capability("db-validate-sales-amount") == "validation.decimal",
            "db1937a validation: money column gets decimal validation");
        Check(capability("db-validate-sales-when") == "validation.date",
            "db1937a validation: date column gets date validation");
        Check(capability("db-validate-sales-name") == "validation.text_length",
            "db1937a validation: required text gets text-length validation");
        Check(capability("db-validate-sales-note") == "",
            "db1937a validation: optional text stays unvalidated");
        // Columns: id A, note B, name C, amount D, when E. fix6
        // counts a row when ANY typed field is non-blank (stronger
        // than db1937's required-field anchor): no single column
        // decides whether a record exists.
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        string json = summary == null ? "" : summary.Args.ToString();
        Check(json.Contains("SUMPRODUCT(--((") &&
              json.Contains("'Sales'!$B$5:$B$") &&
              json.Contains("'Sales'!$C$5:$C$"),
            "db1937a count: summary counts any typed field, not first optional text",
            json);
    }

    private static void DeepAggregateChain()
    {
        // f6 -> f5 -> ... -> f1 -> amount (money), declared in reverse
        // order so each ResolveAggregateMoney pass resolves one level:
        // depth 6 exceeded its internal 4 passes.
        var fields = new List<DbField>
        {
            new DbField { Key = "name", Label = "نام", Type = "text" }
        };
        for (int i = 6; i >= 1; i--)
            fields.Add(new DbField
            {
                Key = "f" + i, Label = "باقی " + i, Type = "formula",
                AggregateSelfMatchField = "name",
                AggregateTerms = new List<AggregateTerm>
                {
                    new AggregateTerm
                    {
                        Entity = "ledger", MatchField = "name",
                        ValueField = i == 1 ? "amount" : "f" + (i - 1),
                        Sign = 1
                    }
                }
            });
        fields.Add(new DbField
            { Key = "amount", Label = "مبلغ", Type = "money" });
        var entity = new DbEntity
        {
            Key = "ledger", Sheet = "دفتر", Title = "دفتر", Fields = fields
        };
        var spec = new DatabaseSpec
        {
            Title = "t", Language = "fa", SampleData = false,
            Entities = new List<DbEntity> { entity }
        };
        DatabaseCompiler.Compile(spec);
        Check(entity.Field("f6").AggregateTerms[0].ValueIsMoney == true,
            "db1937a aggregate: money chain 6 deep resolves to money");
        Check(AccountingSemantics.IsMoneyLike(entity, entity.Field("f6")),
            "db1937a aggregate: deepest aggregate is money-like after compile");
    }
}
