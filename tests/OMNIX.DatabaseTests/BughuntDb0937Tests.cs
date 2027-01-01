using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 9e6b54d, cycle
// 2026-12-24 09:37 Kabul). Each group was proven failing first.
internal static class BughuntDb0937Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        UniqueGuardLiteral();
        MobileImeiSnapshot();
        CurrencyCountNumeric();
        WordOneLineBidi();
        WordPersianDigits();
        PptAlignPadded();
        PptRenamePadded();
        PptBandingBoolForms();
        PptChartLegendWhitespace();
    }

    private static void UniqueGuardLiteral()
    {
        // COUNTIF treats the raw cell as a pattern: "A*1" also counts
        // "AX1", ">30" counts every larger entry -> false duplicates.
        List<string> errors;
        var spec = DatabaseTemplates.Load("mobile_shop", new JObject(),
            out errors);
        Check(spec != null, "bughunt-db0937: mobile template loads",
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var unique = plan.Stages.Where(
            s => s.Id.Contains("ds-unique") || s.Id.Contains("db-uniq")).ToList();
        Check(unique.Count > 0,
            "bughunt-db0937: unique guard stage exists");
        string args = string.Join(" ", unique.Select(
            s => s.Args.ToString(Newtonsoft.Json.Formatting.None)));
        // db0837 superseded COUNTIF+escaped criteria with literal
        // SUMPRODUCT exact equality (same root bug, stronger form).
        Check(args.Contains("SUMPRODUCT(--(") &&
              !args.Contains("COUNTIF($"),
            "bughunt-db0937: unique criteria is literal",
            args);
    }

    private static void MobileImeiSnapshot()
    {
        // Each phones row is one device; two same-model devices at
        // different prices must not share the first device's نرخ فعلی.
        List<string> errors;
        var spec = DatabaseTemplates.Load("mobile_shop", new JObject(),
            out errors);
        if (spec == null) return;
        var price = spec.Entity("sales").Field("price");
        // Final template is stronger: sales.imei is a lookup to
        // phones.imei and the snapshot matches the device itself.
        Check(price.SnapshotFromMatchField == "imei" &&
              spec.Entity("sales").Field("imei").Type == "lookup",
            "bughunt-db0937: mobile price snapshot matches imei",
            price.SnapshotFromMatchField);
    }

    private static void CurrencyCountNumeric()
    {
        // Unseparated count is COUNT(range) (numbers only); the
        // currency-separated count must not count blank/text amounts.
        string formula = ExcelAnalysisPlanner.AggregationFormula(
            "count", "فروش", "F", 5, 204, "G", "افغانی");
        Check(formula.Contains("ISNUMBER"),
            "bughunt-db0937: currency count guards numeric amounts",
            formula);
    }

    private static void WordOneLineBidi()
    {
        string line = WordReview.OneLine(
            "report\u202Efdp.exe\u2066x\u200F", 100);
        Check(!line.Any(c => (c >= '\u202A' && c <= '\u202E') ||
                             (c >= '\u2066' && c <= '\u2069') ||
                             c == '\u200E' || c == '\u200F'),
            "bughunt-db0937: OneLine strips bidi spoofing controls",
            line);
        Check(WordReview.OneLine("می‌شود", 100) == "می‌شود",
            "bughunt-db0937: OneLine keeps ZWNJ");
    }

    private static void WordPersianDigits()
    {
        Check(WordLane.GuardIndex(
                JObject.Parse("{\"index\":\"۳\"}"), "index") == 3,
            "bughunt-db0937: GuardIndex accepts Persian digit");
        Check(!Throws(() => WordLane.ValidateStyleChanges(
                JObject.Parse("{\"bold\":\"۱\"}"))),
            "bughunt-db0937: style bold accepts Persian digit 1");
    }

    private static void PptAlignPadded()
    {
        // Apply trims alignment; the journal field-picker must too,
        // else Reject restores Left while Top was moved.
        foreach (string a in new[] { " top ", "middle ", " bottom" })
        {
            var fields = PowerPointFidelity.ShapeChangedFields(
                "shape.align",
                new JObject { ["alignment"] = a });
            Check(fields.Count == 1 && fields[0] == "Top",
                "bughunt-db0937: padded align '" + a + "' journals Top",
                string.Join(",", fields));
        }
    }

    private static void PptRenamePadded()
    {
        // Apply trims the new name; expected-after must too, else the
        // guard refuses Reject on an untouched shape forever.
        var before = new JournalPptShapeState { Name = "Old" };
        var after = PowerPointFidelity.ExpectedShapeAfter(
            before, "shape.rename",
            new JObject { ["name"] = "  Title  " });
        Check(after != null && after.Name == "Title",
            "bughunt-db0937: rename expected-after is trimmed",
            after == null ? "null" : after.Name);
    }

    private static void PptBandingBoolForms()
    {
        // Apply/journal accept 1/0/Persian digits; preview must too.
        foreach (string json in new[]
            { "{\"horizontal\":1}", "{\"horizontal\":0}",
              "{\"horizontal\":\"۱\"}", "{\"horizontal\":\"۰\"}" })
            Check(!Throws(() => PowerPointFidelity.ValidateBandingArgs(
                    JObject.Parse(json))),
                "bughunt-db0937: banding accepts " + json);
        Check(Throws(() => PowerPointFidelity.ValidateBandingArgs(
                JObject.Parse("{\"horizontal\":\"yes\"}"))),
            "bughunt-db0937: banding still rejects yes");
    }

    private static void PptChartLegendWhitespace()
    {
        // Whitespace-only position: preview passed, apply hid the
        // legend, journal snapshot threw and was swallowed.
        // DescribePreview is not compiled into this test project;
        // assert the preview guard trims before the emptiness check.
        string root = System.IO.Directory.GetCurrentDirectory();
        string src = "";
        for (int i = 0; i < 8 && root != null; i++)
        {
            string p = System.IO.Path.Combine(root,
                "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
            if (System.IO.File.Exists(p))
            { src = System.IO.File.ReadAllText(p); break; }
            root = System.IO.Path.GetDirectoryName(root);
        }
        Check(src.Contains(
                "CapabilityArgs.S(a, \"position\", \"\").Trim().Length == 0"),
            "bughunt-db0937: chart.legend whitespace position rejected");
        var before = new JournalPptShapeState { ChartHasLegend = 1 };
        bool threw = false;
        try
        {
            PowerPointFidelity.ExpectedShapeAfter(
                before, "chart.legend",
                JObject.Parse("{\"position\":\"   \"}"));
        }
        catch (ArgumentException) { threw = true; }
        Check(!threw,
            "bughunt-db0937: chart.legend journal does not throw on whitespace");
    }
}
