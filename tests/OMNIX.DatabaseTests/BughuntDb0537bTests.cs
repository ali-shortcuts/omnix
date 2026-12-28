using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent.Database;

// Database/Excel/PPT bug-hunt regressions (base f07a905, cycle
// 2026-12-25 05:37 Kabul): db0507 backlog — MoneyDecimals rounded
// INR totals to whole rupees (paise hidden under a 2-decimal
// display); the Excel cell rich-text run probe silently skipped
// cells past its 2000-char budget and still claimed reversible;
// the PPT created-content fingerprint claimed SmartArt/OLE
// fail-closed but never checked them, and missed rotation, alt
// text and fill/line colour; the created-sheet content hash
// ignored cell style, comments, hyperlinks and tab colour, so a
// user restyle/annotate after creation was deleted by Reject.
internal static class BughuntDb0537bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        InrPaiseDecimals();
        CellRunProbeBudgetFailClosed();
        PptFingerprintCoverage();
        SheetHashStyleCoverage();
    }

    private static void InrPaiseDecimals()
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            @"{""title"":""t"",""entities"":[{""key"":""ex""," +
            @"""sheet"":""مبادله"",""title"":""مبادله"",""fields"":[" +
            @"{""key"":""qty"",""label"":""مقدار"",""type"":""number""}," +
            @"{""key"":""rate_inr"",""label"":""نرخ (روپیه هندی)"",""type"":""money""}," +
            @"{""key"":""total_inr"",""label"":""مجموع (روپیه هندی)"",""type"":""formula""," +
            @"""formula"":""{qty}*{rate_inr}"",""total"":true}," +
            @"{""key"":""bare_inr"",""label"":""مجموع"",""type"":""formula""," +
            @"""formula"":""{qty}*{rate_inr}""}," +
            @"{""key"":""amount_afn"",""label"":""مبلغ (افغانی)"",""type"":""money""}," +
            @"{""key"":""conv_inr"",""label"":""معادل (روپیه هندی)"",""type"":""formula""," +
            @"""formula"":""{amount_afn}/{rate_inr}""}," +
            @"{""key"":""rate_pkr"",""label"":""نرخ (کلدار)"",""type"":""money""}," +
            @"{""key"":""total_pkr"",""label"":""مجموع (کلدار)"",""type"":""formula""," +
            @"""formula"":""{qty}*{rate_pkr}"",""total"":true}]," +
            @"""rows"":[{""qty"":2.5,""rate_inr"":333.33,""amount_afn"":99.68,""rate_pkr"":70.2}]}]}",
            out errors);
        Check(spec != null, "bughunt-db0537b: INR spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var ex = spec.Entity("ex");
        Check(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("total_inr")) == 2,
            "bughunt-db0537b: INR total keeps paise (2 decimals)",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("total_inr"))));
        Check(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("bare_inr")) == 2,
            "bughunt-db0537b: bare total over INR rate keeps paise",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("bare_inr"))));
        Check(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("conv_inr")) == 2,
            "bughunt-db0537b: AFN->INR conversion rounds paise",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("conv_inr"))));
        Check(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("total_pkr")) == 0,
            "bughunt-db0537b: kaldar total stays whole-unit");
        Check(Math.Abs(AccountingSemantics.RoundMoney(
                ex, ex.Field("total_inr"), 833.325) - 833.33) < 0.001,
            "bughunt-db0537b: RoundMoney keeps INR paise");
    }

    // A text cell longer than the remaining probe budget (or any
    // text cell after the budget is spent) was never probed for
    // mixed runs, yet the snapshot stayed reversible: Reject
    // flattened underline/strike mixes and reported success.
    private static void CellRunProbeBudgetFailClosed()
    {
        string src = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string capture = Slice(src, "public static JournalSnapshot Capture(",
            "public static void StampAfterCells");
        Check(capture.Contains("runProbeBudget") &&
              capture.Contains("snapshot.Truncated = true") &&
              capture.IndexOf("runProbeBudget", StringComparison.Ordinal) <
              capture.Length,
            "bughunt-db0537b: capture has run probe budget");
        // The over-budget branch must fail closed, not just zero
        // the budget and carry on claiming reversible.
        int over = capture.IndexOf("item.Value.Length > runProbeBudget",
            StringComparison.Ordinal);
        string branch = over < 0 ? "" : capture.Substring(over,
            Math.Min(220, capture.Length - over));
        Check(branch.Contains("snapshot.Truncated = true"),
            "bughunt-db0537b: over-budget text cell marks truncated",
            branch);
        Check(capture.Contains("runProbeBudget <= 0") &&
              capture.Contains("item.Value.Length > 1"),
            "bughunt-db0537b: budget-spent text cells fail closed");
    }

    private static void PptFingerprintCoverage()
    {
        string src = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string fp = Slice(src, "private static bool AppendShapeFingerprint",
            "private static string HashFingerprint");
        Check(fp.Contains("msoSmartArt"),
            "bughunt-db0537b: SmartArt shape fails fingerprint closed");
        Check(fp.Contains("msoEmbeddedOLEObject") &&
              fp.Contains("msoLinkedOLEObject") &&
              fp.Contains("msoOLEControlObject"),
            "bughunt-db0537b: OLE shapes fail fingerprint closed");
        Check(fp.Contains("Rotation"),
            "bughunt-db0537b: fingerprint sees shape rotation");
        Check(fp.Contains("AlternativeText"),
            "bughunt-db0537b: fingerprint sees alt text");
        Check(fp.Contains("Fill") && fp.Contains("ForeColor"),
            "bughunt-db0537b: fingerprint sees fill colour");
        Check(fp.Contains("Line") && fp.Contains("DashStyle"),
            "bughunt-db0537b: fingerprint sees line style");
    }

    private static void SheetHashStyleCoverage()
    {
        string src = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string hash = Slice(src, "public static string SheetContentHash",
            "public static void StampSheetContentHashes");
        Check(hash.Contains("NumberFormat"),
            "bughunt-db0537b: sheet hash sees number format");
        Check(hash.Contains("Interior"),
            "bughunt-db0537b: sheet hash sees cell fill");
        Check(hash.Contains("Font"),
            "bughunt-db0537b: sheet hash sees cell font");
        Check(hash.Contains("Comments"),
            "bughunt-db0537b: sheet hash sees comments");
        Check(hash.Contains("Hyperlinks"),
            "bughunt-db0537b: sheet hash sees hyperlinks");
        Check(hash.Contains("Tab"),
            "bughunt-db0537b: sheet hash sees tab colour");
    }

    private static string Slice(string text, string start, string end)
    {
        int at = text.IndexOf(start, StringComparison.Ordinal);
        if (at < 0) return "";
        int stop = text.IndexOf(end, at + start.Length,
            StringComparison.Ordinal);
        return stop > at ? text.Substring(at, stop - at) : "";
    }

    private static string Source(params string[] parts)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = dir;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Directory.GetParent(dir) == null
                ? null : Directory.GetParent(dir).FullName;
        }
        throw new FileNotFoundException(string.Join("/", parts));
    }
}
