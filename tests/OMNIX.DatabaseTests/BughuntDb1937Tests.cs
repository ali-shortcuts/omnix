using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Database/Excel/Word/PPT bug-hunt regressions (base eb114ca, cycle
// 2026-12-24 19:37 Kabul): the 12 confirmed backlog groups. COM-bound
// fixes are source contracts, as in previous shards; pure logic is
// exercised directly.
internal static class BughuntDb1937Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        FormulaValidator();
        LookupEmpty();
        JournalFailClosed();
        SilentCaps();
        FormulaErrorValue();
        TextToColumnsFields();
        SourceContracts();
    }

    private static bool Refused(string formula)
    {
        try { OfficeWriteSafety.ValidateExcelFormula(formula); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void FormulaValidator()
    {
        // CELL("filename") leaks the workbook path, INFO leaks the
        // environment; both were missing from BlockedFunctions.
        Check(Refused("=CELL(\"filename\")"),
            "bughunt-db1937: CELL refused");
        Check(Refused("=INFO(\"osversion\")"),
            "bughunt-db1937: INFO refused");
        Check(Refused("=_xlfn.CELL(\"filename\",A1)"),
            "bughunt-db1937: _xlfn.CELL refused");
        // A double quote inside a single-quoted sheet name is legal
        // Excel; the literal stripper treated it as a string opener,
        // so everything up to the next sheet-name quote was hidden
        // from the blocked-function scan.
        Check(Refused("='a\"'!A1+WEBSERVICE(A1)+'b\"'!A1"),
            "bughunt-db1937: WEBSERVICE hidden behind sheet-name quotes refused");
        Check(Refused("='a\"'!A1&HYPERLINK(A1)&'b\"'!A1"),
            "bughunt-db1937: HYPERLINK hidden behind sheet-name quotes refused");
        // Legal shapes stay legal: apostrophe sheet (doubled ''),
        // quote sheet, doubled-quote string literal.
        Check(!Refused("='O''Brien'!A1+1"),
            "bughunt-db1937: apostrophe sheet name allowed");
        Check(!Refused("='a\"b'!A1+1"),
            "bughunt-db1937: quote sheet name allowed");
        Check(!Refused("=\"x\"\"y\"&A1"),
            "bughunt-db1937: doubled-quote literal allowed");
        Check(!Refused("=SUM('فروش'!A1:A9)"),
            "bughunt-db1937: ordinary sheet ref allowed");
    }

    private static void LookupEmpty()
    {
        // INDEX of an empty matched value cell displays 0; the pull
        // must show blank like the code-side evaluator expects.
        string lookup = FormulaCatalog.LookupValue(
            "$C5", "Items", "B", "E", 5, 204);
        Check(lookup.Contains("IF(INDEX(") &&
              lookup.Contains("=\"\",\"\",INDEX("),
            "bughunt-db1937: lookup empty value pulls blank, not 0",
            lookup);
        string composite = FormulaCatalog.LookupValueComposite(
            "$C5", "$D5", "Items", "B", "C", "E", 5, 204);
        Check(composite.Contains("IF(INDEX(") &&
              composite.Contains("=\"\",\"\",INDEX("),
            "bughunt-db1937: composite lookup empty pulls blank",
            composite);
        string composite3 = FormulaCatalog.LookupValueComposite3(
            "$C5", "$D5", "$F5", "Items", "B", "C", "D", "E", 5, 204);
        Check(composite3.Contains("IF(INDEX(") &&
              composite3.Contains("=\"\",\"\",INDEX("),
            "bughunt-db1937: composite3 lookup empty pulls blank",
            composite3);
    }

    private static JournalEntry Entry(string id, DateTime when,
        JournalState state)
    {
        return new JournalEntry
        {
            Id = id,
            TimestampUtc = when,
            Host = "Excel",
            ToolName = "write_to_cell",
            Title = "t",
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                Sheet = "Sheet1",
                Address = "B2",
                Cells = new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot
                    { Row = 2, Col = 2, Kind = "text", Value = "old" }
                }
            },
            State = state
        };
    }

    private static void JournalFailClosed()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-db1937-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Present-but-unreadable journal ("null" payload): Append
            // must refuse and leave the file byte-identical instead
            // of overwriting the whole history with one entry.
            string path = Path.Combine(dir, "changes.dat");
            File.WriteAllText(path, "null");
            var store = new ChangeJournalStore(path);
            Check(!store.Append(Entry("n1", DateTime.UtcNow,
                    JournalState.PendingReview)),
                "bughunt-db1937: append to unreadable journal refused");
            Check(File.ReadAllText(path) == "null",
                "bughunt-db1937: unreadable journal file preserved");

            // Oversize foreign file: same refusal, no wipe.
            string bigPath = Path.Combine(dir, "big.dat");
            File.WriteAllText(bigPath, new string('x', 17 * 1024 * 1024));
            var bigStore = new ChangeJournalStore(bigPath);
            Check(!bigStore.Append(Entry("n2", DateTime.UtcNow,
                    JournalState.PendingReview)),
                "bughunt-db1937: append to oversize journal refused");
            Check(new FileInfo(bigPath).Length == 17L * 1024 * 1024,
                "bughunt-db1937: oversize journal file preserved");

            // Legacy entry without a document key must not match any
            // document silently.
            Check(!new JournalEntry().MatchesDocument(
                    @"C:\Docs\Book.xlsx"),
                "bughunt-db1937: legacy journal entry matches no document");

            // Caps: pending/RevertFailed are never evicted silently;
            // decided entries go first, undecided overflow is kept
            // (Append refuses instead, below).
            var now = DateTime.UtcNow;
            var many = new List<JournalEntry>();
            for (int i = 0; i < ChangeJournalStore.MaxEntries + 5; i++)
                many.Add(Entry("p" + i, now.AddMinutes(i),
                    JournalState.PendingReview));
            var capped = ChangeJournalStore.ApplyCaps(many, now.AddDays(1));
            Check(capped.Count == ChangeJournalStore.MaxEntries + 5,
                "bughunt-db1937: pending entries never cap-evicted",
                capped.Count.ToString());

            var mixed = new List<JournalEntry>();
            for (int i = 0; i < ChangeJournalStore.MaxEntries + 5; i++)
                mixed.Add(Entry("m" + i, now.AddMinutes(i),
                    i < 10 ? JournalState.Accepted
                           : JournalState.PendingReview));
            mixed.Add(Entry("old-pending",
                now.AddDays(-ChangeJournalStore.MaxAgeDays - 1),
                JournalState.PendingReview));
            mixed.Add(Entry("old-decided",
                now.AddDays(-ChangeJournalStore.MaxAgeDays - 1),
                JournalState.Accepted));
            var mixedCapped = ChangeJournalStore.ApplyCaps(
                mixed, now.AddDays(1));
            Check(mixedCapped.Any(e => e.Id == "old-pending"),
                "bughunt-db1937: old pending entry survives age cap");
            Check(mixedCapped.All(e => e.Id != "old-decided"),
                "bughunt-db1937: old decided entry ages out");
            Check(mixedCapped.Count(e =>
                    e.State == JournalState.PendingReview) ==
                  ChangeJournalStore.MaxEntries - 4,
                "bughunt-db1937: decided evicted before pending",
                mixedCapped.Count.ToString());

            // Append refuses (visibly, return false) when the journal
            // is already full of undecided entries.
            string fullPath = Path.Combine(dir, "full.dat");
            var full = new ChangeJournalStore(fullPath);
            bool seeded = true;
            for (int i = 0; i < ChangeJournalStore.MaxEntries; i++)
                seeded &= full.Append(Entry("f" + i, DateTime.UtcNow,
                    JournalState.PendingReview));
            Check(seeded, "bughunt-db1937: journal seeds to cap");
            Check(!full.Append(Entry("overflow", DateTime.UtcNow,
                    JournalState.PendingReview)),
                "bughunt-db1937: append beyond pending cap refused");
            Check(full.Load().Count == ChangeJournalStore.MaxEntries,
                "bughunt-db1937: refused append evicted nothing",
                full.Load().Count.ToString());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static string SpecJson(int entities, int totalFields)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("{\"title\":\"T\",\"language\":\"en\",\"entities\":[");
        for (int e = 0; e < entities; e++)
        {
            if (e > 0) sb.Append(",");
            sb.Append("{\"key\":\"e").Append(e)
              .Append("\",\"sheet\":\"S").Append(e)
              .Append("\",\"title\":\"S").Append(e)
              .Append("\",\"fields\":[{\"key\":\"id\",\"label\":\"No\",\"type\":\"id\"}");
            for (int f = 0; f < totalFields; f++)
                sb.Append(",{\"key\":\"m").Append(f)
                  .Append("\",\"label\":\"M").Append(f)
                  .Append("\",\"type\":\"money\",\"total\":true}");
            sb.Append("],\"rows\":[]}");
        }
        sb.Append("]}");
        return sb.ToString();
    }

    private static void SilentCaps()
    {
        // excludeValues beyond 16 (or non-string) silently dropped:
        // totals then included rows the model excluded.
        var values = new JArray();
        for (int i = 0; i < 17; i++) values.Add("v" + i);
        string spec = "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"Goods\",\"title\":\"Goods\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"No\",\"type\":\"id\"}," +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"stock\",\"label\":\"Stock\",\"type\":\"formula\"," +
            "\"aggregate\":{\"baseField\":\"id\",\"selfMatchField\":\"name\"," +
            "\"terms\":[{\"entity\":\"goods\",\"matchField\":\"name\"," +
            "\"valueField\":\"id\",\"excludeField\":\"name\"," +
            "\"excludeValues\":" + values.ToString(
                Newtonsoft.Json.Formatting.None) + "}]}}],\"rows\":[]}]}";
        List<string> errors;
        var parsed = DatabaseSpecParser.Parse(spec, out errors);
        Check(parsed == null && errors.Any(
                e => e.Contains("excludeValues")),
            "bughunt-db1937: excludeValues over 16 is a spec error",
            string.Join("; ", errors));

        // Auto summary metrics beyond MaxMetrics: the preview must
        // say metrics were dropped instead of silently omitting.
        var big = DatabaseSpecParser.Parse(SpecJson(8, 6), out errors);
        Check(big != null, "bughunt-db1937: cap spec parses",
            string.Join("; ", errors));
        if (big != null)
        {
            var plan = DatabaseCompiler.Compile(big);
            string preview = DatabaseCompiler.PreviewText(big, plan);
            Check(preview.Contains("Warning"),
                "bughunt-db1937: dropped auto metrics warned in preview",
                "metrics=" + big.Summary.Metrics.Count +
                " stages=" + plan.Stages.Count);
        }

        // Design tiers dropped at the stage cap must be warned too.
        var huge = DatabaseSpecParser.Parse(SpecJson(8, 15), out errors);
        Check(huge != null, "bughunt-db1937: huge spec parses",
            string.Join("; ", errors));
        if (huge != null)
        {
            var plan = DatabaseCompiler.Compile(huge);
            string preview = DatabaseCompiler.PreviewText(huge, plan);
            Check(plan.Stages.Count <=
                    DatabaseCompiler.MaxCompiledStages &&
                  preview.Contains("Warning"),
                "bughunt-db1937: dropped design stages warned in preview",
                "stages=" + plan.Stages.Count);
        }
    }

    private static void FormulaErrorValue()
    {
        // Value2 read-back of an error cell is the CVErr int code;
        // Verify must not call that a verified success. A text cell
        // holding the literal string stays text, not an error.
        Check(ExcelCapabilityPlan.IsExcelErrorValue(-2146826281),
            "bughunt-db1937: #DIV/0! code is an error value");
        Check(ExcelCapabilityPlan.IsExcelErrorValue(-2146826238),
            "bughunt-db1937: #N/A code is an error value");
        Check(!ExcelCapabilityPlan.IsExcelErrorValue("#DIV/0!"),
            "bughunt-db1937: literal error text is not an error value");
        Check(!ExcelCapabilityPlan.IsExcelErrorValue(0) &&
              !ExcelCapabilityPlan.IsExcelErrorValue(null) &&
              !ExcelCapabilityPlan.IsExcelErrorValue(3.5),
            "bughunt-db1937: ordinary values are not error values");
    }

    private static void TextToColumnsFields()
    {
        Check(OfficeWriteSafety.TextToColumnsFieldCount(
                "a,b,c", ',', false) == 3,
            "bughunt-db1937: field count plain");
        Check(OfficeWriteSafety.TextToColumnsFieldCount(
                "\"a,b\",c", ',', false) == 2,
            "bughunt-db1937: field count quoted delimiter");
        Check(OfficeWriteSafety.TextToColumnsFieldCount(
                "a,,b", ',', true) == 2 &&
              OfficeWriteSafety.TextToColumnsFieldCount(
                "a,,b", ',', false) == 3,
            "bughunt-db1937: field count consecutive delimiters");
        Check(OfficeWriteSafety.TextToColumnsFieldCount(
                "a,b,", ',', false) == 3,
            "bughunt-db1937: field count trailing delimiter");
        Check(OfficeWriteSafety.TextToColumnsFieldCount(
                "", ',', false) == 1,
            "bughunt-db1937: field count empty");
    }

    private static string Read(string relative)
    {
        string path = relative.Replace('/', Path.DirectorySeparatorChar);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static void SourceContracts()
    {
        // #1 preview pins sheet + workbook into approved arguments.
        string engine = Read(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("PinPreviewTarget") &&
              engine.Contains("_pinnedWorkbook"),
            "bughunt-db1937: preview pins sheet and workbook");
        Check(engine.Contains("workbook changed since preview"),
            "bughunt-db1937: apply refuses a switched workbook");

        // #3 text_to_columns footprint bound + no silent overwrite +
        // explicit field format.
        string excel = Read(
            "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        Check(excel.Contains("TextToColumnsFieldCount") &&
              excel.Contains("would overwrite") &&
              excel.Contains("xlTextFormat"),
            "bughunt-db1937: text_to_columns bounded, no silent overwrite");

        // #11 Verify rejects error-typed formula results.
        string batch = Read("src/OMNIX.Core/Tools/ExcelCellBatch.cs");
        Check(batch.Contains("IsExcelErrorValue"),
            "bughunt-db1937: formula error is not verified success");

        // #4 PPT table revert: unknown-size refusal before mutation.
        string ppt = Read(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        int guard = ppt.IndexOf("unknownBeforeSize", StringComparison.Ordinal);
        int mutate = ppt.IndexOf("table.Rows.Add", StringComparison.Ordinal);
        Check(guard >= 0 && mutate > guard &&
              ppt.IndexOf("if (unknownBeforeSize)",
                  StringComparison.Ordinal) < mutate,
            "bughunt-db1937: PPT table revert checks before mutating");

        // #7 snapshot failure is visible, never silent-empty.
        string word = Read("src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(word.Contains("will not be revertible"),
            "bughunt-db1937: Word snapshot failure warned in preview");
        Check(ppt.Contains("notesUnreadable"),
            "bughunt-db1937: unread PPT notes not recorded as empty");

        // #12 partial PPT apply still stamps identity (finally),
        // with a new-slide id diff so a pre-existing slide at the
        // target index is never stamped for deletion.
        Check(ppt.Contains("StampPendingSnapshots") &&
              ppt.Contains("finally"),
            "bughunt-db1937: PPT identity stamped even on partial apply");
        Check(ppt.Contains("slideIdsBefore"),
            "bughunt-db1937: new slide identified by id diff");
    }
}
