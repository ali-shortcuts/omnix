using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Database/Word bug-hunt regressions (base b931d34, cycle
// 2026-12-25 01:37 Kabul): Jalali aggregate match digit
// canonicalisation; Word format/structure revert guards.
internal static class BughuntDb0137bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        JalaliAggregateMatch();
        JalaliAggregateAlsoMatch();
        JalaliExcludeAndUnique();
        WordRevertGuards();
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string AllArgs(CompiledDatabasePlan plan)
    {
        return string.Join("\n", plan.Stages.Select(
            st => st.Args == null ? "" : st.Args.ToString()));
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = Path.Combine(path, part);
            if (File.Exists(path)) return File.ReadAllText(path);
            cwd = Directory.GetParent(cwd) == null
                ? null : Directory.GetParent(cwd).FullName;
        }
        return "";
    }

    // Aggregate matched ON a jalali-date key: validation accepts
    // Dari/Arabic/fullwidth digits and stores them verbatim, so a
    // self row typed ۱۴۰۳/۰۷/۱۵ never matched movement rows typed
    // 1403/07/15 in the exact SUMIFS — the total showed zero while
    // the summary mirror (canonical samples) expected the sum.
    private static void JalaliAggregateMatch()
    {
        var spec = Parse(
            "{\"title\":\"فروش روزانه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"days\",\"sheet\":\"روزها\",\"title\":\"روزها\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"total\",\"label\":\"مجموع\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"day\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"day\"," +
            "\"valueField\":\"amount\",\"sign\":1}]}}]," +
            "\"rows\":[{\"day\":\"1403/07/15\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"day\":\"1403/07/15\",\"amount\":500}]}]}",
            "bughunt-db0137b: jalali aggregate spec parses");
        if (spec == null) return;
        string args = AllArgs(DatabaseCompiler.Compile(spec));
        Check(args.Contains("SUMPRODUCT(") && args.Contains("SUBSTITUTE(") &&
              args.Contains("۰") && args.Contains("٠") &&
              args.Contains("０"),
            "bughunt-db0137b: jalali aggregate canonicalises digits",
            args.Length > 400 ? args.Substring(0, 400) : args);
    }

    // Same gap on the also/also2 dimension (name + jalali day).
    private static void JalaliAggregateAlsoMatch()
    {
        var spec = Parse(
            "{\"title\":\"موجودی روزانه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"stock\",\"sheet\":\"موجودی\",\"title\":\"موجودی\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"name\",\"label\":\"جنس\",\"type\":\"text\"}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"sold\",\"label\":\"فروش روز\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"item\"," +
            "\"alsoMatchField\":\"day\",\"alsoSelfField\":\"day\"," +
            "\"valueField\":\"qty\",\"sign\":1}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"day\":\"1403/07/15\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"item\":\"برنج\",\"day\":\"1403/07/15\",\"qty\":3}]}]}",
            "bughunt-db0137b: jalali also-match spec parses");
        if (spec == null) return;
        string args = AllArgs(DatabaseCompiler.Compile(spec));
        Check(args.Contains("SUMPRODUCT(") && args.Contains("SUBSTITUTE("),
            "bughunt-db0137b: jalali also-match canonicalises digits");
    }

    // Jalali exclude literal + unique guard, same cross-script gap.
    private static void JalaliExcludeAndUnique()
    {
        var spec = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\",\"entities\":[{\"key\":\"days\"," +
            "\"sheet\":\"روزها\",\"title\":\"روزها\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\",\"unique\":true}" +
            ",{\"key\":\"total\",\"label\":\"مجموع\",\"type\":\"formula\"," +
            "\"aggregate\":{\"selfMatchField\":\"day\",\"terms\":[" +
            "{\"entity\":\"sales\",\"matchField\":\"item\"," +
            "\"excludeField\":\"day\"," +
            "\"excludeValues\":[\"۱۴۰۳/۷/۱۵\"]," +
            "\"valueField\":\"amount\",\"sign\":1}]}}]," +
            "\"rows\":[{\"day\":\"1403/07/16\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}" +
            ",{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"item\":\"1403/07/16\",\"day\":\"1403/07/15\",\"amount\":500}]}]}",
            "bughunt-db0137b: jalali exclude spec parses");
        if (spec == null) return;
        string args = AllArgs(DatabaseCompiler.Compile(spec));
        Check(args.Contains("<>\\\"1403/07/15\\\"") &&
              !args.Contains("۱۴۰۳/۷/۱۵"),
            "bughunt-db0137b: jalali exclude literal canonicalised");
        Check(args.Contains("SUMPRODUCT(--((") &&
              args.Split(new[] { "SUBSTITUTE(" },
                    StringSplitOptions.None).Length - 1 >= 60,
            "bughunt-db0137b: jalali unique guard canonicalises digits");
    }

    private static void WordRevertGuards()
    {
        // After-format signature survives the partial-failure copy.
        var snap = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordRangeText,
            BeforeText = "old", AfterText = "new",
            HasWordParaState = true,
            WordAfterParaState = "Normal|0|1|8.00|12.00|0|11.00|-1|Calibri|11.00|-1|B Nazanin|0"
        };
        Check(snap.ForPartialFailure().WordAfterParaState ==
              snap.WordAfterParaState,
            "bughunt-db0137b: after-format survives partial copy");

        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("StampWordAfterParaState") &&
              word.Contains("WordParaStateSignature") &&
              word.Contains("formatting has changed since OMNIX"),
            "bughunt-db0137b: Word format revert guard present");
        int probes = word.Split(new[] { "WordRangeUnrestorable(" },
            StringSplitOptions.None).Length - 1;
        Check(probes >= 6,
            "bughunt-db0137b: unrestorable probe also at revert",
            probes.ToString());
        string journal = Source("src", "OMNIX.Core", "Tools",
            "ChangeJournal.cs");
        Check(journal.Contains("WordAfterParaState") &&
              journal.Contains("capSnapshot(snapshot.WordAfterParaState"),
            "bughunt-db0137b: after-format capped in journal");
    }
}
