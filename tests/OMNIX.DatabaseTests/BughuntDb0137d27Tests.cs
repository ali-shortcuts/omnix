using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// db0137d27 (2026-12-27 01:37 Kabul, database lane). Backlog:
// (1) expected-value mirror trimmed sample text while Excel
//     *IF(S) criteria are space-significant: a padded sample
//     (" alpha ") counted in the mirror, zero in Excel, so the
//     postcondition failed a correct build; a space-only cell
//     read as blank for CriteriaBlank and invisible to count,
//     while COUNTIF("") skips it and COUNTA counts it.
// (2) DeleteSheets had no visible-sheet / structure-protection
//     guard and no partial-failure retry: deleting every visible
//     created sheet threw mid-loop after some sheets were gone,
//     and the retry then refused because targets were missing.
// (3) built-sheet identity markers were never cleaned up:
//     Reject/worksheet.delete left #REF! defined names behind.
// (4) style hash above 5000 cells fingerprinted only a few bulk
//     particles (font size/italic, pattern, alignment, locked,
//     validation operator/prompts... were invisible to Reject).
// (5) Infinity average/sum: total/count overflowed to Infinity
//     for two 1e308 rows (Excel AVERAGE is finite) and a sum
//     overflow emitted an Infinity expected value.
// (6) programmatic canonicalisation gaps: Compile never ran the
//     parser's CanonicalizeStoredValues / metric-criteria
//     canonicalisation, so post-mutation padded choices, +93
//     phones and fa-digit criteria compiled to verified zeros.
// Fresh: sheet hash missed CF/validation outside UsedRange,
// quote-prefix/theme style particles, extra PageSetup particles
// and chart geometry.
internal static class BughuntDb0137d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        SpaceMirror();
        ProgrammaticCanonicalisation();
        InfinityAverageSum();
        DeleteSheetsAndMarkers();
        StyleHashBulk();
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "Tools", "Tools.cs")))
                break;
            cwd = Path.GetDirectoryName(cwd);
        }
        string path = cwd ?? Directory.GetCurrentDirectory();
        foreach (string part in parts)
            path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static DatabaseSpec ParseOk(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    // Expected values carried by db-summary formula checks,
    // keyed by metric index (address B5+i).
    private static Dictionary<int, JToken> SummaryExpected(
        CompiledDatabasePlan plan)
    {
        var map = new Dictionary<int, JToken>();
        var summary = plan.Stages.FirstOrDefault(
            s => s.Id == "db-summary");
        if (summary == null) return map;
        foreach (var c in summary.Checks.OfType<JObject>())
        {
            if ((string)c["kind"] != "formula") continue;
            string address = (string)c["address"] ?? "";
            int row;
            if (address.StartsWith("B") &&
                int.TryParse(address.Substring(1), out row))
                map[row - DatabaseCompiler.DataStartRow] =
                    c["value"];
        }
        return map;
    }

    private const string ItemsJson =
        "{\"title\":\"T\",\"language\":\"en\",\"capacity\":20," +
        "\"entities\":[{\"key\":\"items\",\"sheet\":\"Items\"," +
        "\"title\":\"Items\",\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"," +
        "\"required\":true}," +
        "{\"key\":\"amount\",\"label\":\"Amount\"," +
        "\"type\":\"number\"}," +
        "{\"key\":\"kind\",\"label\":\"Kind\",\"type\":\"choice\"," +
        "\"choices\":[\"Cash\",\"Card\"]}]," +
        "\"rows\":[{\"name\":\" alpha \",\"amount\":10," +
        "\"kind\":\"Cash\"}," +
        "{\"name\":\"alpha\",\"amount\":20,\"kind\":\"Card\"}," +
        "{\"name\":\" \",\"amount\":30,\"kind\":\"Cash\"}," +
        "{\"name\":\"\",\"amount\":40,\"kind\":\"Card\"}]}]," +
        "\"summary\":{\"sheet\":\"Summary\",\"title\":\"Summary\"," +
        "\"metrics\":[{\"label\":\"Alpha\",\"entity\":\"items\"," +
        "\"field\":\"name\",\"criteria\":\"alpha\"," +
        "\"aggregate\":\"countif\"}]}}";

    private static void SpaceMirror()
    {
        var spec = ParseOk(ItemsJson,
            "db0137 space: fixture parses");
        if (spec == null) return;
        // Blank-criteria sum and record count as programmatic
        // metrics (CriteriaBlank has no JSON spelling).
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "BlankName", Entity = "items",
            Field = "name", SumField = "amount",
            CriteriaBlank = true, Aggregate = "sumif"
        });
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "Records", Entity = "items",
            Aggregate = "count"
        });
        var expected = SummaryExpected(
            DatabaseCompiler.Compile(spec));
        Check(expected.ContainsKey(0) &&
              (double)expected[0] == 1,
            "db0137 space: padded sample does not match criteria",
            expected.ContainsKey(0)
                ? expected[0].ToString() : "missing");
        Check(expected.ContainsKey(1) &&
              (double)expected[1] == 40,
            "db0137 space: space-only cell is not blank criteria",
            expected.ContainsKey(1)
                ? expected[1].ToString() : "missing");
        // Record count is any-typed-field (CountAnyField), not
        // COUNTA of name: the ""-name row still carries amount
        // and kind, so all 4 records count, space-only included.
        Check(expected.ContainsKey(2) &&
              (double)expected[2] == 4,
            "db0137 space: count mirror counts space-only cell",
            expected.ContainsKey(2)
                ? expected[2].ToString() : "missing");
    }

    private static void ProgrammaticCanonicalisation()
    {
        var spec = ParseOk(ItemsJson,
            "db0137 canon: fixture parses");
        if (spec == null) return;
        var items = spec.Entities[0];
        // Post-mutation spellings the parser would canonicalise.
        items.Field("kind").Choices =
            new List<string> { " Cash ", "Card" };
        items.Rows[0]["kind"] = " Cash ";
        items.Rows[2]["kind"] = " Cash ";
        items.Fields.Add(new DbField
        {
            Key = "phone", Label = "Phone", Type = "phone"
        });
        items.Rows[0]["phone"] = "+93 700 123 456";
        spec.Summary.Metrics.Clear();
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "CashCount", Entity = "items",
            Field = "kind", Criteria = " Cash ",
            Aggregate = "countif"
        });
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "FeeCount", Entity = "items",
            Field = "amount", Criteria = "۲۰",
            Aggregate = "countif"
        });
        spec.Summary.Metrics.Add(new DbMetric
        {
            Label = "PhoneCount", Entity = "items",
            Field = "phone", Criteria = "+93 700 123 456",
            Aggregate = "countif"
        });
        var plan = DatabaseCompiler.Compile(spec);
        Check(items.Field("kind").Choices[0] == "Cash" &&
              (string)items.Rows[0]["kind"] == "Cash",
            "db0137 canon: padded choice/row trimmed at compile",
            string.Join("/", items.Field("kind").Choices));
        Check(spec.Summary.Metrics[0].Criteria == "Cash" &&
              spec.Summary.Metrics[1].Criteria == "20",
            "db0137 canon: criteria trimmed/fa-digit canonical",
            spec.Summary.Metrics[0].Criteria + "|" +
            spec.Summary.Metrics[1].Criteria);
        Check((string)items.Rows[0]["phone"] == "0700 123 456" &&
              spec.Summary.Metrics[2].Criteria == "0700 123 456",
            "db0137 canon: +93 phone stored/criteria canonical",
            (string)items.Rows[0]["phone"] + "|" +
            spec.Summary.Metrics[2].Criteria);
        var expected = SummaryExpected(plan);
        Check(expected.Count == 3 &&
              (double)expected[0] == 2 &&
              (double)expected[1] == 1 &&
              (double)expected[2] == 1,
            "db0137 canon: expected values match canonical cells",
            string.Join(";", expected.Select(
                kv => kv.Key + "=" + kv.Value)));
        // Second compile of the canonicalised spec is stable.
        var again = SummaryExpected(
            DatabaseCompiler.Compile(spec));
        Check(again.Count == 3 && (double)again[0] == 2,
            "db0137 canon: compile canonicalisation idempotent");
    }

    private static void InfinityAverageSum()
    {
        // Typed samples are capped at 15 digits, but a chained
        // formula field squares past 1e308 in aggregate: the
        // mirror total overflowed to Infinity while Excel
        // AVERAGE stays finite and SUM reads #NUM!.
        var spec = ParseOk(
            "{\"title\":\"T\",\"language\":\"en\"," +
            "\"capacity\":20,\"entities\":[{\"key\":\"items\"," +
            "\"sheet\":\"Items\",\"title\":\"Items\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\"," +
            "\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"Amount\"," +
            "\"type\":\"number\"}]," +
            "\"rows\":[{\"name\":\"A\",\"amount\":100000000000000}," +
            "{\"name\":\"B\",\"amount\":100000000000000}]}]," +
            "\"summary\":{\"sheet\":\"Summary\"," +
            "\"title\":\"Summary\",\"metrics\":[" +
            "{\"label\":\"Avg\",\"entity\":\"items\"," +
            "\"field\":\"amount\",\"aggregate\":\"average\"}," +
            "{\"label\":\"Sum\",\"entity\":\"items\"," +
            "\"field\":\"amount\",\"aggregate\":\"sum\"}]}}",
            "db0137 infinity: fixture parses");
        if (spec == null) return;
        var items = spec.Entities[0];
        string prev = "amount";
        for (int i = 1; i <= 4; i++)
        {
            items.Fields.Add(new DbField
            {
                Key = "f" + i, Label = "F" + i,
                Type = "formula",
                Formula = "{" + prev + "}*{" + prev + "}"
            });
            prev = "f" + i;
        }
        // f5 = 1e294, f6 = 1e308: average finite, sum overflows.
        items.Fields.Add(new DbField
        {
            Key = "f5", Label = "F5", Type = "formula",
            Formula = "{f4}*{f2}*{amount}"
        });
        items.Fields.Add(new DbField
        {
            Key = "f6", Label = "F6", Type = "formula",
            Formula = "{f5}*{amount}", Total = true
        });
        foreach (var metric in spec.Summary.Metrics)
            metric.Field = "f6";
        var plan = DatabaseCompiler.Compile(spec);
        var expected = SummaryExpected(plan);
        double f4 = 1e308;
        Check(expected.ContainsKey(0) &&
              Math.Abs((double)expected[0] / f4 - 1) < 1e-9,
            "db0137 infinity: average stays finite at 1e308",
            expected.ContainsKey(0)
                ? expected[0].ToString() : "missing");
        Check(!expected.ContainsKey(1),
            "db0137 infinity: overflowing sum emits no check",
            expected.ContainsKey(1)
                ? expected[1].ToString() : "");
        bool anyNonFinite = plan.Stages.Any(st =>
            st.Checks != null && st.Checks
                .OfType<JObject>()
                .Any(c => c["value"] != null &&
                    c["value"].Type == JTokenType.Float &&
                    (double.IsInfinity((double)c["value"]) ||
                     double.IsNaN((double)c["value"]))));
        Check(!anyNonFinite,
            "db0137 infinity: no stage check carries Infinity");
        // Programmatic typed sample past the parser's 15-digit
        // cap (or non-finite) compiled clean before.
        items.Rows[0]["amount"] = 1e20;
        bool threw = false;
        try { DatabaseCompiler.Compile(spec); }
        catch (ArgumentException) { threw = true; }
        Check(threw,
            "db0137 infinity: programmatic sample cap mirrored");
    }

    private static void DeleteSheetsAndMarkers()
    {
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        int at = excel.IndexOf("private static bool DeleteSheets",
            StringComparison.Ordinal);
        string delete = at < 0 ? "" : excel.Substring(at);
        Check(delete.Contains("xlSheetVisible") &&
              delete.Contains("visible"),
            "db0137 delete: visible-sheet guard before delete");
        Check(delete.Contains("ProtectStructure"),
            "db0137 delete: structure-protection guard");
        Check(delete.Contains("remaining") &&
              delete.Contains("retry"),
            "db0137 delete: partial failure reports retry state");
        Check(!delete.Contains(
                "targets.Count != seen.Count"),
            "db0137 delete: already-deleted sheets allow retry");
        Check(excel.Contains("CleanupSheetMarker"),
            "db0137 marker: cleanup helper exists");
        Check(delete.Contains("CleanupSheetMarker"),
            "db0137 marker: Reject cleans deleted markers");
        string extensions = Source("src", "OMNIX.Core",
            "Context", "OfficeCapabilityExtensions.cs");
        int wsAt = extensions.IndexOf(
            "case \"worksheet.delete\"",
            StringComparison.Ordinal);
        string wsDelete = wsAt < 0 ? ""
            : extensions.Substring(wsAt, Math.Min(1400,
                extensions.Length - wsAt));
        Check(wsDelete.Contains("CleanupSheetMarker"),
            "db0137 marker: worksheet.delete cleans marker");
    }

    private static void StyleHashBulk()
    {
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        // db0207d27: bulk particles live in the shared
        // StyleBulkParticles helper (whole range + blocks).
        int at = excel.IndexOf("private static string StyleBulkParticles",
            StringComparison.Ordinal);
        string bulk = at < 0 ? "" : excel.Substring(at,
            Math.Min(4200, excel.Length - at));
        foreach (string particle in new[]
        {
            "used.Font.Size", "used.Font.Italic",
            "used.Font.Underline", "used.Font.Strikethrough",
            "used.Interior.Pattern",
            "used.Interior.PatternColor",
            "used.VerticalAlignment", "used.Orientation",
            "used.IndentLevel", "used.ShrinkToFit",
            "used.Locked", "used.FormulaHidden",
            "used.Borders.Weight", "used.Borders.Color"
        })
            Check(bulk.Contains(particle),
                "db0137 stylebulk: hashes " + particle);
        // db0207d27: shared ValidationHashLine helper.
        int vAt = excel.IndexOf("private static string ValidationHashLine",
            StringComparison.Ordinal);
        string validation = vAt < 0 ? "" : excel.Substring(vAt,
            Math.Min(2600, excel.Length - vAt));
        foreach (string particle in new[]
        {
            "v.Operator", "v.IgnoreBlank", "v.InCellDropdown",
            "v.ShowInput", "v.InputTitle", "v.ShowError",
            "v.ErrorTitle", "v.AlertStyle"
        })
            Check(validation.Contains(particle),
                "db0137 validationbulk: hashes " + particle);
        // Fresh: CF/validation outside UsedRange, quote-prefix
        // and theme particles, PageSetup + chart geometry.
        Check(excel.Contains("ws.Cells.FormatConditions"),
            "db0137 hash: CF outside UsedRange fingerprinted");
        Check(excel.Contains("QuotePrefix"),
            "db0137 hash: quote-prefix fingerprinted");
        Check(excel.Contains("ThemeColor"),
            "db0137 hash: theme colour fingerprinted");
        Check(excel.Contains("FirstPageNumber") &&
              excel.Contains("DifferentFirstPageHeaderFooter"),
            "db0137 hash: extra PageSetup particles");
        Check(excel.Contains("chart.Left") &&
              excel.Contains("chart.Width"),
            "db0137 hash: chart geometry fingerprinted");
    }
}
