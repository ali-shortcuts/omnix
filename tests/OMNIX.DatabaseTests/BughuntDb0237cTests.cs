using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent.Database;

// Database/Word/PPT bug-hunt regressions (base 5ce2a54, cycle
// 2026-12-25 02:37 Kabul): indirect Jalali summary via
// autoFrom/lookup; snapshot fill before Jalali normalisation.
internal static class BughuntDb0237cTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        IndirectJalaliSummary();
        SnapshotJalaliAlsoMatch();
        WordTrackChangesAndMixedFormat();
        PptCreatedDeleteGuard();
    }

    // Created slide/shape Reject deleted by stable id alone: any
    // later user edit (new text, added shapes) on the created
    // slide/shape was silently destroyed. Stamp a content hash at
    // apply and refuse the delete when it no longer matches.
    private static void PptCreatedDeleteGuard()
    {
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string journal = Source("src", "OMNIX.Core", "Tools",
            "ChangeJournal.cs");
        Check(journal.Contains("PptCreatedContentHash") &&
              journal.Contains(
                  "PptCreatedContentHash = PptCreatedContentHash"),
            "bughunt-db0237c: created-content hash survives partial copy");
        Check(CountOf(ppt, "PptCreatedContentHash") >= 4 &&
              ppt.Contains("CreatedSlideContentHash") &&
              ppt.Contains("CreatedShapeContentHash"),
            "bughunt-db0237c: PPT created slide/shape hash stamped+guarded",
            CountOf(ppt, "PptCreatedContentHash").ToString());
        Check(ppt.Contains(
                  "has been edited since OMNIX created it; not deleting"),
            "bughunt-db0237c: PPT created delete refuses edited content");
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

    private static int CountOf(string text, string needle)
    {
        return text.Split(new[] { needle },
            StringSplitOptions.None).Length - 1;
    }

    // paragraph.write / rewrite snapshots never checked Track
    // Changes (template/cell/find-replace did): apply landed as a
    // tracked deletion+insertion yet Reject was offered, and turning
    // Track Changes ON after apply made the revert itself a pending
    // revision the journal reported as Rejected. Mixed-format
    // paragraphs (mixed bold/size, same colour) likewise kept
    // Reject: only mixed colour set Truncated, restore skipped the
    // wdUndefined fields and flattened the paragraph while the
    // text-only read-back reported success.
    private static void WordTrackChangesAndMixedFormat()
    {
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("WordTrackChangesBlocker") &&
              CountOf(word, "WordTrackChangesBlocker(") >= 5,
            "bughunt-db0237c: Word track-changes blocker at snapshot+revert",
            CountOf(word, "WordTrackChangesBlocker(").ToString());
        Check(word.Contains("WordParaStateIsMixed") &&
              CountOf(word, "WordParaStateIsMixed(") >= 4,
            "bughunt-db0237c: Word mixed-format probe at capture sites",
            CountOf(word, "WordParaStateIsMixed(").ToString());
        Check(word.Contains(
                  "catch { snap.HasWordParaState = false; " +
                  "snap.Truncated = true; }") &&
              word.Contains(
                  "catch { cellSnap.HasWordParaState = false; " +
                  "cellSnap.Truncated = true; }"),
            "bughunt-db0237c: Word format capture failure disables Reject");
        Check(word.Contains("Paragraphs.Count > 1"),
            "bughunt-db0237c: Word multi-paragraph range disables Reject");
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

    // Summary criteria on a text autoFrom field pulling a jalali-date
    // value: the pulled cell carries the target cell verbatim (user
    // may type ۱۴۰۳/۰۷/۱۵ there), but only a direct jalali-date
    // criteria field got digit canonicalisation — the گزارش counted
    // zero for every cross-script row, and a fa-digit criteria was
    // never canonicalised either. Same for a lookup onto a jalali
    // field (drop-down offers the stored spellings verbatim).
    private static void IndirectJalaliSummary()
    {
        var spec = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\"," +
            "\"summary\":{\"metrics\":[{\"label\":\"فروش روز\",\"entity\":\"sales\"," +
            "\"field\":\"day_label\",\"criteria\":\"۱۴۰۳/۷/۱۵\"," +
            "\"sumField\":\"amount\",\"aggregate\":\"sumif\"}]}," +
            "\"entities\":[" +
            "{\"key\":\"days\",\"sheet\":\"روزها\",\"title\":\"روزها\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}]," +
            "\"rows\":[{\"name\":\"شنبه\",\"day\":\"1403/07/15\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"روز\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"days\",\"field\":\"name\"}}" +
            ",{\"key\":\"day_label\",\"label\":\"تاریخ روز\",\"type\":\"text\"," +
            "\"autoFrom\":{\"entity\":\"days\",\"matchField\":\"name\"," +
            "\"valueField\":\"day\"}}" +
            ",{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"item\":\"شنبه\",\"amount\":500}]}]}",
            "bughunt-db0237c: indirect jalali summary spec parses");
        if (spec != null)
        {
            Check(spec.Summary.Metrics[0].Criteria == "1403/07/15",
                "bughunt-db0237c: indirect jalali criteria canonicalised",
                spec.Summary.Metrics[0].Criteria);
            string args = AllArgs(DatabaseCompiler.Compile(spec));
            Check(args.Contains("SUBSTITUTE(") &&
                  args.Contains("1403/07/15") &&
                  !args.Contains("۱۴۰۳/۷/۱۵"),
                "bughunt-db0237c: indirect jalali summary canonicalises digits");
        }

        var lookup = Parse(
            "{\"title\":\"دفتر\",\"language\":\"fa\"," +
            "\"summary\":{\"metrics\":[{\"label\":\"ثبت روز\",\"entity\":\"entries\"," +
            "\"field\":\"day_ref\",\"criteria\":\"1403/07/15\"," +
            "\"aggregate\":\"countif\"}]}," +
            "\"entities\":[" +
            "{\"key\":\"days\",\"sheet\":\"روزها\",\"title\":\"روزها\",\"fields\":[" +
            "{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\",\"required\":true}]," +
            "\"rows\":[{\"day\":\"1403/07/15\"}]}," +
            "{\"key\":\"entries\",\"sheet\":\"ثبت\",\"title\":\"ثبت\",\"fields\":[" +
            "{\"key\":\"day_ref\",\"label\":\"تاریخ\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"days\",\"field\":\"day\"}}" +
            ",{\"key\":\"note\",\"label\":\"یادداشت\",\"type\":\"text\"}]," +
            "\"rows\":[{\"day_ref\":\"1403/07/15\",\"note\":\"x\"}]}]}",
            "bughunt-db0237c: lookup jalali summary spec parses");
        if (lookup != null)
        {
            string args = AllArgs(DatabaseCompiler.Compile(lookup));
            Check(args.Contains("SUBSTITUTE("),
                "bughunt-db0237c: lookup jalali summary canonicalises digits");
        }
    }

    // Snapshot fill ran before sample Jalali dates were canonicalised:
    // a sale row typed ۱۴۰۳/۷/۱۵ never matched the catalogue row
    // 1403/07/15 on the also dimension, so نرخ ثابت stayed blank even
    // though both stored cells canonicalise to the same day and the
    // live نرخ فعلی helper (MATCH over stored cells) finds the price.
    private static void SnapshotJalaliAlsoMatch()
    {
        var spec = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"day\":\"1403/07/15\",\"sell_price\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}" +
            ",{\"key\":\"day\",\"label\":\"تاریخ\",\"type\":\"jalali-date\"}" +
            ",{\"key\":\"rate\",\"label\":\"نرخ ثابت (افغانی)\",\"type\":\"money\"," +
            "\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\"," +
            "\"valueField\":\"sell_price\",\"alsoMatchField\":\"day\"," +
            "\"alsoSelfField\":\"day\"}}]," +
            "\"rows\":[{\"good\":\"برنج\",\"day\":\"۱۴۰۳/۷/۱۵\"}]}]}",
            "bughunt-db0237c: snapshot jalali spec parses");
        if (spec == null) return;
        var rate = spec.Entity("sales").Rows[0]["rate"];
        Check(rate != null && Convert.ToDouble(rate) == 100,
            "bughunt-db0237c: snapshot fills across jalali digit scripts",
            rate == null ? "(null)" : rate.ToString());
    }
}
