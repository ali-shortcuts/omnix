using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;

// db0837b (parallel Excel hunt, verified): padded choice values
// broke auto-summary/exclusion mirrors; RoundMoney disagreed
// with Excel ROUND on halfway cents; text autoFrom could pull
// numeric values summary criteria never match; phone summary
// criteria were never canonicalised (verified zero); division
// currency conversion rounded only from AFN.
internal static class BughuntDb0837bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join(";", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;

        // 1. Padded choice: stored choice + row canonicalise to
        // the trimmed spelling auto-summary criteria use.
        var padded = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"capacity\":20," +
            "\"entities\":[{\"key\":\"sales\",\"sheet\":\"فروش\"," +
            "\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی \",\"دالر\"]}]," +
            "\"rows\":[{\"amount\":100,\"currency\":\"افغانی \"}]}]}",
            "db0837b: padded choice spec parses");
        if (padded != null)
        {
            var field = padded.Entity("sales").Field("currency");
            Check(field.Choices.Contains("افغانی") &&
                  !field.Choices.Any(c => c != c.Trim()),
                "db0837b: choices trimmed at parse",
                string.Join("/", field.Choices));
            Check((string)padded.Entity("sales").Rows[0]["currency"] ==
                  "افغانی",
                "db0837b: padded row canonicalised",
                (string)padded.Entity("sales").Rows[0]["currency"]);
        }

        // 2. RoundMoney = Excel ROUND on halfway cents.
        var money = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"capacity\":20," +
            "\"entities\":[{\"key\":\"sales\",\"sheet\":\"فروش\"," +
            "\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ (دالر)\",\"type\":\"money\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (دالر)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*{rate}\",\"total\":true}]," +
            "\"rows\":[{\"qty\":1,\"rate\":1.005}]}]}",
            "db0837b: money spec parses");
        if (money != null)
        {
            var entity = money.Entity("sales");
            var total = entity.Field("total");
            Check(Math.Abs(AccountingSemantics.RoundMoney(
                      entity, total, 1.005) - 1.01) < 1e-9,
                "db0837b: roundmoney 1.005 -> 1.01",
                AccountingSemantics.RoundMoney(
                    entity, total, 1.005).ToString());
            Check(Math.Abs(AccountingSemantics.RoundMoney(
                      entity, total, 35.855) - 35.86) < 1e-9,
                "db0837b: roundmoney 35.855 -> 35.86");
            Check(Math.Abs(AccountingSemantics.RoundMoney(
                      entity, total, 1.004) - 1.00) < 1e-9,
                "db0837b: roundmoney 1.004 -> 1.00");
        }

        // 3. Text autoFrom pulling a numeric value refuses.
        List<string> autoErrors;
        var auto = DatabaseSpecParser.Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"capacity\":20," +
            "\"entities\":[" +
            "{\"key\":\"products\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"price\",\"label\":\"قیمت\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"price\":500}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"products\",\"field\":\"name\"}}," +
            "{\"key\":\"price_text\",\"label\":\"قیمت متن\",\"type\":\"text\"," +
            "\"autoFrom\":{\"entity\":\"products\",\"matchField\":\"name\"," +
            "\"valueField\":\"price\"}}]," +
            "\"rows\":[{\"item\":\"برنج\"}]}]}",
            out autoErrors);
        Check(auto == null && autoErrors.Any(e =>
                  e.Contains("price_text") || e.Contains("autoFrom")),
            "db0837b: text autoFrom numeric pull refused",
            string.Join(";", autoErrors));

        // 4. Phone summary criteria canonicalise; invalid refuses.
        var phone = Parse(
            "{\"title\":\"مشتریان\",\"language\":\"fa\",\"capacity\":20," +
            "\"entities\":[{\"key\":\"customers\",\"sheet\":\"مشتریان\"," +
            "\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"phone\",\"label\":\"شماره تماس\",\"type\":\"phone\"}]," +
            "\"rows\":[{\"name\":\"احمد\",\"phone\":\"+93 700 123 456\"}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"تماس\",\"entity\":\"customers\",\"field\":\"phone\"," +
            "\"criteria\":\"+93 700 123 456\",\"aggregate\":\"countif\"}]}}",
            "db0837b: phone summary spec parses");
        if (phone != null)
        {
            // Stored/criteria shape is the spaced canonical
            // 0700 123 456 (db0407/db2207), so COUNTIF matches.
            Check(phone.Summary.Metrics[0].Criteria == "0700 123 456",
                "db0837b: phone criteria canonicalised",
                phone.Summary.Metrics[0].Criteria);
            var plan = DatabaseCompiler.Compile(phone);
            var summary = plan.Stages.FirstOrDefault(
                s => s.Id == "db-summary");
            string rows = summary == null ? "" :
                summary.Args["rows"].ToString();
            Check(rows.Contains("0700 123 456"),
                "db0837b: phone summary formula canonical", rows);
        }
        List<string> phoneErrors;
        var badPhone = DatabaseSpecParser.Parse(
            "{\"title\":\"مشتریان\",\"language\":\"fa\",\"capacity\":20," +
            "\"entities\":[{\"key\":\"customers\",\"sheet\":\"مشتریان\"," +
            "\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"phone\",\"label\":\"شماره تماس\",\"type\":\"phone\"}]," +
            "\"rows\":[{\"phone\":\"0700123456\"}]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"تماس\",\"entity\":\"customers\",\"field\":\"phone\"," +
            "\"criteria\":\"12345\",\"aggregate\":\"countif\"}]}}",
            out phoneErrors);
        Check(badPhone == null,
            "db0837b: invalid phone criteria refused",
            string.Join(";", phoneErrors));

        // 5. PKR -> USD division conversion rounds to cents.
        var conv = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"capacity\":20," +
            "\"entities\":[{\"key\":\"sales\",\"sheet\":\"فروش\"," +
            "\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"amount_pkr\",\"label\":\"مبلغ (کلدار)\",\"type\":\"money\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ تبادله\",\"type\":\"number\"}," +
            "{\"key\":\"total_usd\",\"label\":\"مجموع (دالر)\",\"type\":\"formula\"," +
            "\"formula\":\"{amount_pkr}/{rate}\",\"total\":true}]," +
            "\"rows\":[{\"amount_pkr\":10000,\"rate\":280}]}]}",
            "db0837b: conversion spec parses");
        if (conv != null)
        {
            var entity = conv.Entity("sales");
            Check(AccountingSemantics.MoneyDecimals(
                      entity, entity.Field("total_usd")) == 2,
                "db0837b: pkr->usd division rounds cents");
            string formula = DatabaseCompiler.FormulaFor(conv,
                entity, entity.Field("total_usd"), 5, 24);
            Check(formula.Contains("ROUND("),
                "db0837b: pkr->usd formula rounds", formula);
        }
    }
}
