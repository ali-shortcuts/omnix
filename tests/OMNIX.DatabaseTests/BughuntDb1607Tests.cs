using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 805cb5e, cycle
// 2026-12-24 16:07 Kabul). COM-bound fixes are source contracts,
// as in previous shards.
internal static class BughuntDb1607Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        JalaliCriteria();
        GregorianCriteria();
        WordCaretCodes();
        WordInvisibleOptional();
        PptRequiredTextAndInvisible();
    }

    private static void WordCaretCodes()
    {
        // ^? (any character), ^= (en dash) and ^% (section mark)
        // were missing from both caret-code lists: simulation
        // promised an exact 0 / "nothing would change" for find
        // "^?" while Word's ReplaceAll rewrites every character,
        // and the plain-text safety gate let them through.
        foreach (string code in new[] { "^?", "^=", "^%" })
        {
            var plan = WordReview.SimulateFindReplace(
                "abc", code, "X", false, false);
            Check(!plan.MatchCountReliable && !plan.Reversible &&
                  plan.NotReversibleReason != null &&
                  plan.NotReversibleReason.Contains("^ codes"),
                "bughunt-db1607: find " + code + " is a Word code",
                plan.MatchCount + " " + plan.NotReversibleReason);
            Check(Throws(() =>
                      OMNIX.Core.Security.OfficeWriteSafety
                          .ValidateWordFindReplace(code, "X")),
                "bughunt-db1607: safety gate refuses find " + code);
            Check(Throws(() =>
                      OMNIX.Core.Security.OfficeWriteSafety
                          .ValidateWordFindReplace("a", code)),
                "bughunt-db1607: safety gate refuses replace " + code);
        }
        var literal = WordReview.SimulateFindReplace(
            "a^b", "^^", "x", true, false);
        Check(literal.MatchCount == 1 && literal.Reversible,
            "bughunt-db1607: ^^ literal caret still works");
    }

    private static void WordInvisibleOptional()
    {
        // Invisible-only OPTIONAL fields returned the ZWNJ, and
        // every caller tests Length > 0: the letter title was
        // invisible and [نام اداره] was never listed as a
        // placeholder. U+2061 (function application) was in
        // neither invisible list, so it passed even required.
        Check(WordLane.CleanField("\u200C", "organization", 100, false) == "",
            "bughunt-db1607: invisible optional field is absent");
        Check(WordLane.CleanField("می‌شود", "organization", 100, false) ==
              "می‌شود",
            "bughunt-db1607: interior ZWNJ optional still legal");
        Check(Throws(() => WordLane.CleanField(
                  "\u2061", "subject", 100, true)),
            "bughunt-db1607: U+2061 required field refused");
        var letter = WordLane.PlanLetter(new JObject
        {
            ["subject"] = "موضوع",
            ["body"] = "متن",
            ["organization"] = "\u200C"
        });
        Check(letter.Placeholders.Contains("[نام اداره]"),
            "bughunt-db1607: invisible organization lists placeholder",
            string.Join(",", letter.Placeholders));
    }

    private static void PptRequiredTextAndInvisible()
    {
        // Missing/null text silently cleared footer, chart title
        // and alt text (only explicit "" is the intentional
        // clear); DescribePreview is COM-bound, source contract.
        // Provenance (DB4): callers migrated from the local
        // RequiredTextArg helper to the shared
        // CapabilityArgs.RequiredText, which refuses
        // missing/null/non-string the same way and still allows
        // explicit "" to clear; the dead helper was removed.
        string ppt = File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        Check(ppt.Contains("CapabilityArgs.RequiredText(a, \"text\")") &&
              ppt.Contains("CapabilityArgs.RequiredText(a, \"altText\")") &&
              ppt.Contains("CapabilityArgs.RequiredText(a, \"title\")"),
            "bughunt-db1607: footer/alt/title require present text");
        // Invisible-only names/text passed every guard: ZWSP is
        // a format char, Trim leaves it, IsNullOrWhiteSpace is
        // false. Lone surrogates passed ValidateBoundedName.
        Check(Throws(() => PowerPointFidelity.ValidateBoundedName(
                  "\u200B", "name", 255)),
            "bughunt-db1607: invisible section name refused");
        Check(Throws(() => PowerPointFidelity.ValidateBoundedName(
                  "\uD800", "name", 255)),
            "bughunt-db1607: lone-surrogate name refused");
        Check(PowerPointFidelity.ValidateBoundedName(
                  "بخش می‌شود", "name", 255) == "بخش می‌شود",
            "bughunt-db1607: interior ZWNJ name still legal");
        Check(Throws(() => PowerPointFidelity.AppendNotesText(
                  "موجود", "\u200B\u2060")),
            "bughunt-db1607: invisible notes append refused");
        Check(!PowerPointFidelity.HasVisibleText("\u200B\u2060") &&
              PowerPointFidelity.HasVisibleText("می‌شود"),
            "bughunt-db1607: ppt visible-text judgement");
    }

    private static void JalaliCriteria()
    {
        // Jalali sample cells are canonicalised to yyyy/mm/dd
        // Latin text, but summary criteria were not: a Persian-
        // digit or unpadded criteria ("۱۴۰۳/۷/۱۵", "1403/7/15")
        // compiled a COUNTIF that could never match the stored
        // cell, and the mirror compared raw sample text, so the
        // گزارش showed a verified zero forever. An impossible
        // Jalali criteria passed validation the same way.
        var spec = Parse(
            @"{""title"":""حاضری"",""language"":""fa"",""entities"":[" +
            @"{""key"":""attendance"",""sheet"":""حاضری"",""title"":""حاضری"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""name"",""label"":""نام"",""type"":""text""}," +
            @"{""key"":""day"",""label"":""تاریخ"",""type"":""jalali-date""}," +
            @"{""key"":""amount"",""label"":""مبلغ"",""type"":""money""}]," +
            @"""rows"":[{""name"":""احمد"",""day"":""۱۴۰۳/۷/۱۵"",""amount"":5}," +
            @"{""name"":""محمود"",""day"":""1403/07/16"",""amount"":7}]}]," +
            @"""summary"":{""sheet"":""گزارش"",""title"":""گزارش"",""metrics"":[" +
            @"{""label"":""حاضران روز اول"",""entity"":""attendance"",""field"":""day""," +
            @"""criteria"":""1403/7/15"",""aggregate"":""countif""}," +
            @"{""label"":""مبلغ روز اول"",""entity"":""attendance"",""field"":""day""," +
            @"""criteria"":""۱۴۰۳/۰۷/۱۵"",""sumField"":""amount"",""aggregate"":""sumif""}]}}",
            "bughunt-db1607: jalali criteria spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        string rows = summary == null ? "" : summary.Args["rows"].ToString();
        Check(rows.Contains("1403/07/15") &&
              !rows.Contains("1403/7/15") &&
              !rows.Contains("۱۴۰۳"),
            "bughunt-db1607: jalali criteria canonicalised to stored text",
            rows);
        var checks = summary == null
            ? new List<JObject>()
            : summary.Checks.OfType<JObject>()
                .Where(c => (string)c["kind"] == "formula").ToList();
        Check(checks.Count == 2 &&
              (double)checks[0]["value"] == 1 &&
              (double)checks[1]["value"] == 5,
            "bughunt-db1607: jalali expected values 1 and 5",
            string.Join(";", checks.Select(c => c.ToString())));

        List<string> errors;
        var dead = DatabaseSpecParser.Parse(
            @"{""title"":""حاضری"",""language"":""fa"",""entities"":[" +
            @"{""key"":""attendance"",""sheet"":""حاضری"",""title"":""حاضری"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""day"",""label"":""تاریخ"",""type"":""jalali-date""}]," +
            @"""rows"":[{""day"":""1403/07/15""}]}]," +
            @"""summary"":{""sheet"":""گزارش"",""title"":""گزارش"",""metrics"":[" +
            @"{""label"":""ناممکن"",""entity"":""attendance"",""field"":""day""," +
            @"""criteria"":""1403/13/40"",""aggregate"":""countif""}]}}",
            out errors);
        Check(dead == null &&
              errors.Any(e => e.Contains("Jalali")),
            "bughunt-db1607: impossible jalali criteria refused",
            string.Join("; ", errors));
    }

    private static void GregorianCriteria()
    {
        // Same hole on Gregorian date fields: criteria
        // "2024/01/01" or Persian digits missed the DATE()
        // exact form (TryParseExact yyyy-MM-dd only), so Excel
        // parsed the slash text as a serial while the mirror
        // compared text and expected 0 — formula and check
        // disagreed. Non-date criteria on a date field was a
        // dead metric that passed validation.
        var spec = Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""amount"",""label"":""مبلغ"",""type"":""money""}," +
            @"{""key"":""day"",""label"":""تاریخ میلادی"",""type"":""date""}]," +
            @"""rows"":[{""amount"":5,""day"":""2024-01-01""}," +
            @"{""amount"":7,""day"":""2024-01-02""}]}]," +
            @"""summary"":{""sheet"":""گزارش"",""title"":""گزارش"",""metrics"":[" +
            @"{""label"":""مبلغ روز اول"",""entity"":""sales"",""field"":""day""," +
            @"""criteria"":""2024/1/1"",""sumField"":""amount"",""aggregate"":""sumif""}," +
            @"{""label"":""شمار روز دوم"",""entity"":""sales"",""field"":""day""," +
            @"""criteria"":""۲۰۲۴-۰۱-۰۲"",""aggregate"":""countif""}]}}",
            "bughunt-db1607: gregorian criteria spec parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        string rows = summary == null ? "" : summary.Args["rows"].ToString();
        Check(rows.Contains("DATE(2024,1,1)") &&
              rows.Contains("DATE(2024,1,2)"),
            "bughunt-db1607: slash/Persian gregorian criteria use DATE()",
            rows);
        var checks = summary == null
            ? new List<JObject>()
            : summary.Checks.OfType<JObject>()
                .Where(c => (string)c["kind"] == "formula").ToList();
        Check(checks.Count == 2 &&
              (double)checks[0]["value"] == 5 &&
              (double)checks[1]["value"] == 1,
            "bughunt-db1607: gregorian expected values 5 and 1",
            string.Join(";", checks.Select(c => c.ToString())));

        List<string> errors;
        var dead = DatabaseSpecParser.Parse(
            @"{""title"":""فروش"",""language"":""fa"",""entities"":[" +
            @"{""key"":""sales"",""sheet"":""فروش"",""title"":""فروش"",""fields"":[" +
            @"{""key"":""id"",""label"":""نمبر"",""type"":""id""}," +
            @"{""key"":""day"",""label"":""تاریخ میلادی"",""type"":""date""}]," +
            @"""rows"":[{""day"":""2024-01-01""}]}]," +
            @"""summary"":{""sheet"":""گزارش"",""title"":""گزارش"",""metrics"":[" +
            @"{""label"":""مرده"",""entity"":""sales"",""field"":""day""," +
            @"""criteria"":""حاضر"",""aggregate"":""countif""}]}}",
            out errors);
        Check(dead == null &&
              errors.Any(e => e.Contains("Gregorian")),
            "bughunt-db1607: non-date gregorian criteria refused",
            string.Join("; ", errors));
    }
}
