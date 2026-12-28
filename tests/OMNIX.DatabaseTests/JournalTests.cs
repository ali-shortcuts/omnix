using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Area-C competitor backlog tests: undo journal (state machine, caps,
// persistence round-trip), general write targeting/citations derivation.
// Pure logic only; COM capture/restore needs real Office (unproven here).
internal static class JournalTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    private static JournalEntry ExcelEntry(string id, DateTime when, JournalState state)
    {
        return new JournalEntry
        {
            Id = id,
            TimestampUtc = when,
            Host = "Excel",
            // Saved-workbook identity (db2207: keyless entries are
            // evidence-only, never reversible).
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\Docs\Book.xlsx"),
            ToolName = ToolNames.WriteToCell,
            Title = "Excel — Sheet1 — write_to_cell",
            TargetLabel = "\"Sheet1\" B2",
            Before = "B2 currently = old",
            After = "B2 will contain: new",
            Citations = new List<CellCitation>
            {
                new CellCitation
                {
                    Sheet = "Sheet1", Address = "B2",
                    Label = ToolNames.WriteToCell, Kind = CitationKind.GeneralTarget
                }
            },
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                Sheet = "Sheet1",
                Address = "B2",
                Cells = new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot
                    {
                        Row = 2, Col = 2, Kind = "formula", Value = "=SUM(A1:A9)",
                        NumberFormat = "#,##0", FontName = "Calibri", FontSize = 11,
                        Bold = 1, Italic = 0, FillColorOle = "65535"
                    }
                },
                // db0307: unstamped ExcelRange is evidence-only.
                AfterCells = new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot
                    { Row = 2, Col = 2, Kind = "text", Value = "new" }
                }
            },
            State = state
        };
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        DateTime now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

        // --- state machine: accept/reject per change ---
        var entry = ExcelEntry("e1", now, JournalState.PendingReview);
        Check(entry.Reversible, "journal: excel range snapshot is reversible");
        Check(entry.Accept(), "journal: accept pending");
        Eq(JournalState.Accepted, entry.State, "journal: accepted state");
        Check(entry.Accept(), "journal: accept is idempotent");

        var rejected = ExcelEntry("e2", now, JournalState.PendingReview);
        rejected.MarkRejected(true, null);
        Eq(JournalState.Rejected, rejected.State, "journal: rejected+reverted terminal");
        Check(!rejected.Accept(), "journal: cannot accept after reject");

        var failed = ExcelEntry("e3", now, JournalState.PendingReview);
        failed.MarkRejected(false, "sheet gone");
        Eq(JournalState.RevertFailed, failed.State, "journal: failed revert stays reviewable");
        Eq("sheet gone", failed.RevertError, "journal: revert error recorded");
        Check(failed.Accept(), "journal: accept after failed revert");

        var noSnapshot = ExcelEntry("e4", now, JournalState.PendingReview);
        noSnapshot.Snapshot = null;
        Check(!noSnapshot.Reversible, "journal: no snapshot = not reversible");
        var truncated = ExcelEntry("e5", now, JournalState.PendingReview);
        truncated.Snapshot.Truncated = true;
        Check(!truncated.Reversible, "journal: truncated snapshot = no partial revert");

        // --- caps in Prepare ---
        var big = ExcelEntry("big", now, JournalState.PendingReview);
        big.Before = new string('x', ChangeJournalStore.MaxBeforeAfterChars + 500);
        big.Snapshot.Cells = Enumerable.Range(0, ChangeJournalStore.MaxSnapshotCells + 10)
            .Select(i => new JournalCellSnapshot
            {
                Row = i + 1, Col = 1, Kind = "text",
                Value = new string('y', ChangeJournalStore.MaxCellValueChars + 100)
            }).ToList();
        ChangeJournalStore.Prepare(big);
        Check(big.Before.Length <= ChangeJournalStore.MaxBeforeAfterChars + 1,
            "journal: before text capped");
        // 2000 cells x 4000 chars also exceeds the total cell-text
        // budget: cells are dropped (evidence-only) so one entry
        // can never write an unloadable >16MB journal file.
        Check(big.Snapshot.Cells == null,
            "journal: oversize snapshot cells dropped");
        Check(big.Snapshot.Truncated && !big.Reversible,
            "journal: over-cap snapshot marked truncated");

        var noId = ExcelEntry(null, default(DateTime), JournalState.PendingReview);
        ChangeJournalStore.Prepare(noId);
        Check(!string.IsNullOrEmpty(noId.Id), "journal: id assigned");
        Check(noId.TimestampUtc != default(DateTime), "journal: timestamp assigned");

        // --- age + count caps, decided dropped before pending ---
        var many = new List<JournalEntry>();
        for (int i = 0; i < ChangeJournalStore.MaxEntries + 5; i++)
            many.Add(ExcelEntry("m" + i, now.AddMinutes(i),
                i < 10 ? JournalState.Accepted : JournalState.PendingReview));
        many.Add(ExcelEntry("old", now.AddDays(-ChangeJournalStore.MaxAgeDays - 1),
            JournalState.PendingReview));
        var capped = ChangeJournalStore.ApplyCaps(many, now.AddMinutes(1000));
        Eq(ChangeJournalStore.MaxEntries, capped.Count, "journal: count cap");
        // Undecided entries are never evicted silently (db1937):
        // the old pending entry survives the age cap; decided
        // entries absorb the count cap instead.
        Check(capped.Any(e => e.Id == "old"),
            "journal: old pending entry survives age cap");
        Check(capped.Count(e => e.State == JournalState.PendingReview) >=
              ChangeJournalStore.MaxEntries - 5,
            "journal: pending entries survive before decided ones");

        // --- persistence round-trip (temp file; DPAPI only on Windows) ---
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-journal-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ChangeJournalStore(Path.Combine(dir, "changes.dat"));
            Eq(0, store.Load().Count, "journal: empty store loads empty");
            var persisted = ExcelEntry("p1", DateTime.UtcNow, JournalState.PendingReview);
            Check(store.Append(persisted), "journal: append persists");
            var loaded = store.Load();
            Eq(1, loaded.Count, "journal: one entry after append");
            Eq("=SUM(A1:A9)", loaded[0].Snapshot.Cells[0].Value,
                "journal: formula snapshot round-trips");
            Eq("Sheet1", loaded[0].Citations[0].Sheet, "journal: citation round-trips");
            Check(loaded[0].Reversible, "journal: loaded entry still reversible");

            loaded[0].Accept();
            Check(store.UpdateState(loaded[0]), "journal: state update persists");
            Eq(JournalState.Accepted, store.Load()[0].State,
                "journal: accepted state round-trips");

            // Corrupt file must not throw or wedge the journal.
            File.WriteAllText(Path.Combine(dir, "changes.dat"), "{not json");
            Eq(0, store.Load().Count, "journal: corrupt file loads empty, no throw");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // --- general targeting / citations derivation ---
        var cell = WriteTargeting.Derive("Excel", ToolNames.WriteToCell,
            "{\"sheet\":\"شاگردان\",\"address\":\"B2\",\"value\":5}");
        Eq(1, cell.Citations.Count, "targeting: write_to_cell citation");
        Eq("B2", cell.Citations[0].Address, "targeting: write_to_cell address exact");
        Eq(CitationKind.GeneralTarget, cell.Citations[0].Kind, "targeting: general kind");

        var capability = WriteTargeting.Derive("Excel", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"range.clear_contents\",\"args\":{\"sheet\":\"Data\",\"address\":\"A1:C9\"}}");
        Eq("Data", capability.Citations[0].Sheet, "targeting: capability sheet");
        Eq("A1:C9", capability.Citations[0].Address, "targeting: capability range exact");
        Eq("range.clear_contents", capability.Citations[0].Label,
            "targeting: capability label is capability id");

        var table = WriteTargeting.Derive("Excel", ToolNames.CreateDataTable,
            "{\"sheet\":\"NewSheet\",\"headers\":[\"a\"],\"rows\":[]}");
        Eq("NewSheet", table.Citations[0].Sheet, "targeting: new table sheet");

        var slide = WriteTargeting.Derive("PowerPoint", ToolNames.AddSpeakerNotes,
            "{\"slide\":3,\"notes\":\"hi\"}");
        Eq("Slide 3 notes", slide.Label, "targeting: slide notes label");

        var shape = WriteTargeting.Derive("PowerPoint", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"shape.text\",\"args\":{\"slide\":2,\"shape\":\"Title 1\",\"text\":\"x\"}}");
        Eq("Slide 2 / Title 1", shape.Label, "targeting: slide/shape label");

        var paragraph = WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"paragraph.write\",\"args\":{\"paragraph\":14,\"text\":\"x\"}}");
        Eq("¶14", paragraph.Label, "targeting: word paragraph label");

        var malformed = WriteTargeting.Derive("Excel", ToolNames.WriteToCell, "not json");
        Eq(0, malformed.Citations.Count, "targeting: malformed args = no invented citation");

        var noTarget = WriteTargeting.Derive("Word", ToolNames.RewriteSelectedText,
            "{\"text\":\"new\"}");
        Eq(0, noTarget.Citations.Count,
            "targeting: selection rewrite has no arg-derived citation (adapter refines)");

        // --- targeting: slide.add index, capability case, Word scopes ---
        var slideAdd = WriteTargeting.Derive("PowerPoint", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"slide.add\",\"args\":{\"index\":5,\"layout\":\"text\"}}");
        Eq("Slide 5 (new)", slideAdd.Label, "targeting: slide.add names insertion index");
        var mixedCase = WriteTargeting.Derive("PowerPoint", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"Shape.Text\",\"args\":{\"slide\":2,\"shape\":\"Title 1\",\"text\":\"x\"}}");
        Eq("Slide 2 / Title 1", mixedCase.Label,
            "targeting: capability case normalized like the engine");
        Eq("shape.text", mixedCase.Citations[0].Label,
            "targeting: citation label is the normalized capability id");
        var header = WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"header.set\",\"args\":{\"text\":\"x\"}}");
        Eq("Header (current section)", header.Label, "targeting: header scope named");
        Eq(0, header.Citations.Count, "targeting: scope label invents no citation");
        var findReplace = WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"text.find_replace\",\"args\":{\"find\":\"a\",\"replace\":\"b\"}}");
        Eq("Document (find/replace, main story)", findReplace.Label,
            "targeting: find/replace document scope named");
        var selection = WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"selection.font\",\"args\":{\"bold\":true}}");
        Eq("Selection", selection.Label, "targeting: selection scope named");
        var wordCell = WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"table.cell_text\",\"args\":{\"row\":2,\"column\":3,\"text\":\"x\"}}");
        Eq("Table cell R2C3 (current table)", wordCell.Label,
            "targeting: word table cell named");
        var pptCell = WriteTargeting.Derive("PowerPoint", ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"table.cell_text\",\"args\":{\"slide\":4,\"shape\":\"Table 1\",\"row\":2,\"column\":3,\"text\":\"x\"}}");
        Eq("Slide 4 / Table 1 cell R2C3", pptCell.Label,
            "targeting: ppt table cell named");

        // --- partial-COM journal: guard-safe snapshots only ---
        var partialWord = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordRangeText, WordStart = 10,
            BeforeText = "old", AfterText = "new"
        };
        Check(!partialWord.ForPartialFailure().Truncated,
            "partial: guarded word snapshot stays reversible");
        Check(!partialWord.Truncated,
            "partial: ForPartialFailure does not mutate the input");
        var unguardedNotes = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointNotesText, SlideIndex = 2,
            BeforeText = "old notes"
        };
        Check(unguardedNotes.ForPartialFailure().Truncated,
            "partial: text snapshot without after-guard is not reversible");
        var guardedShape = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointShapeText, SlideIndex = 2,
            ShapeName = "Title 1", BeforeText = "old", AfterText = "new"
        };
        Check(!guardedShape.ForPartialFailure().Truncated,
            "partial: guarded shape snapshot stays reversible");
        var newSheets = new JournalSnapshot
        {
            Kind = JournalRevertKind.ExcelNewSheets,
            Sheets = new List<string> { "Data" }
        };
        Check(newSheets.ForPartialFailure().Truncated,
            "partial: failed sheet creation never offers delete-revert");
        var newSlideNoId = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointNewSlide, SlideIndex = 3,
            AfterText = "Title"
        };
        Check(newSlideNoId.ForPartialFailure().Truncated,
            "partial: new slide without stable id is not reversible");
        var newSlideWithId = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointNewSlide, SlideIndex = 3,
            SlideId = 257, AfterText = "Title",
            PptCreatedContentHash = "abc" // db0507
        };
        Check(!newSlideWithId.ForPartialFailure().Truncated,
            "partial: new slide with captured SlideID stays reversible");
        var excelRange = new JournalSnapshot
        {
            Kind = JournalRevertKind.ExcelRange, Sheet = "Data", Address = "A1"
        };
        // db0107: without stamped after-cells a partial ExcelRange
        // cannot prove what landed, so it is evidence-only.
        Check(excelRange.ForPartialFailure().Truncated,
            "partial: excel range without after-state is evidence-only");

        var partialEntry = ExcelEntry("partial", now, JournalState.PendingReview);
        partialEntry.PartialFailure = new string('e', 900);
        ChangeJournalStore.Prepare(partialEntry);
        Check(partialEntry.IsPartial, "partial: entry reports IsPartial");
        Check(partialEntry.PartialFailure.Length <= 501,
            "partial: failure text capped for storage");
        Check(partialEntry.Accept(), "partial: accept keeps whatever landed");

        // --- visual loop: real layout ids + final-capture reserve ---
        foreach (string id in new[]
            { "shape.textbox", "table.add", "chart.insert", "pivot.create",
              "slide.duplicate", "toc.insert", "header.set" })
            Check(VisualLoop.IsLayoutSensitiveCapability(id),
                "visual: layout capability " + id);
        Check(!VisualLoop.IsLayoutSensitiveCapability("image.insert"),
            "visual: dead capability id removed");
        Check(!VisualLoop.IsLayoutSensitiveCapability("paragraph.write"),
            "visual: paragraph.write captured at final verify, not per step");
        Check(VisualLoop.Decide("insert_slide", true, false,
                VisualLoop.MaxCapturesPerRequest - 2, false, true, true).Capture,
            "visual: layout capture allowed before reserve");
        var reserved = VisualLoop.Decide("insert_slide", true, false,
            VisualLoop.MaxCapturesPerRequest - 1, false, true, true);
        Check(!reserved.Capture && reserved.Reason == "capture_reserved_for_final",
            "visual: last capture reserved for final result");
        Check(VisualLoop.Decide("verify_execution_plan", true, false,
                VisualLoop.MaxCapturesPerRequest - 1, false, true, true).Capture,
            "visual: final result uses the reserved capture");
        Check(VisualLoop.Decide("insert_slide", false, false,
                VisualLoop.MaxCapturesPerRequest - 1, false, true, true).Capture,
            "visual: failure uses the reserved capture");

        // --- plan/checkpoint bounds ---
        Check(PlanLimits.IsResumableStepCount(36),
            "plan: 36-step checkpoint resumable");
        Check(PlanLimits.IsResumableStepCount(113),
            "plan: compiled-size checkpoint resumable (was rejected)");
        Check(!PlanLimits.IsResumableStepCount(PlanLimits.MaxCheckpointSteps + 1),
            "plan: oversized checkpoint rejected");
        Check(!PlanLimits.IsResumableStepCount(0),
            "plan: empty checkpoint rejected");
        Eq(PlanLimits.MaxCompiledPlanSteps, PlanLimits.MaxCheckpointSteps,
            "plan: checkpoint bound mirrors compiled bound");

        // --- deterministic document/deck compiler ---
        var deck = DocumentCompiler.CompileDeck(JArray.Parse(
            "[{\"title\":\"عنوان\",\"body\":\"نکتهٔ اول\\nنکتهٔ دوم\",\"notes\":\"یادداشت\"}," +
            "{\"title\":\"خلاصه\",\"body\":\"پایان\"}]"), 4);
        Eq(3, deck.Count, "compiler: deck steps = slides + notes step");
        Eq("slide-4", (string)deck[0]["id"], "compiler: slide id at startIndex");
        Eq("insert_slide", (string)deck[0]["tool"], "compiler: slide tool");
        Eq("4", (string)deck[0]["args"]["index"], "compiler: slide index arg");
        Eq("notes-4", (string)deck[1]["id"], "compiler: notes step follows its slide");
        Eq("slide-5", (string)deck[2]["id"], "compiler: second slide index advances");
        var deckChecks = (JArray)deck[0]["checks"];
        Check(deckChecks.OfType<JObject>().Any(c =>
                (string)c["kind"] == "text" && (bool?)c["exact"] == true &&
                (string)c["placeholder"] == "title"),
            "compiler: exact title check on title placeholder, not shape 1");
        Check(deckChecks.OfType<JObject>().Any(c =>
                (string)c["kind"] == "text" &&
                (string)c["placeholder"] == "body"),
            "compiler: exact body check on body placeholder, not shape 2");
        Check(!deckChecks.OfType<JObject>().Any(c => c["shape"] != null),
            "compiler: no shape-index checks (master orders placeholders)");
        Check(!deck.OfType<JObject>().Any(s =>
                (string)s["args"]["capability"] == "text.paragraph"),
            "compiler: no alignment steps fighting insert_slide design");

        var doc = DocumentCompiler.CompileWordSections("گزارش",
            JArray.Parse("[{\"heading\":\"مقدمه\",\"body\":\"متن\"}]"), true);
        Eq(3, doc.Count, "compiler: word title+heading+body steps");
        Eq(true, (bool)doc[0]["args"]["args"]["requireBlankDocument"],
            "compiler: first paragraph carries blank guard");
        Eq(false, (bool)doc[1]["args"]["args"]["requireBlankDocument"],
            "compiler: later paragraphs do not re-require blank");
        Eq("", (string)doc[1]["args"]["args"]["expectedBefore"],
            "compiler: append paragraphs expect empty target");
        var docChecks = (JArray)doc[1]["checks"];
        Check(docChecks.OfType<JObject>().Any(c =>
                (string)c["kind"] == "paragraph_style" && (int)c["styleId"] == -2),
            "compiler: heading style id check");
        Check(docChecks.OfType<JObject>().Any(c =>
                (string)c["kind"] == "paragraph_format" &&
                (string)c["alignment"] == "right" && (bool)c["rtl"]),
            "compiler: rtl paragraph format check");

        Check(Throws(() => DocumentCompiler.CompileDeck(
                JArray.Parse("[{\"title\":\"\",\"body\":\"\"}]"), 1)),
            "compiler: empty slide rejected with repair hint");
        Check(Throws(() => DocumentCompiler.CompileWordSections("t",
                JArray.Parse("[{\"heading\":\"h\",\"body\":\"\"}]"), true)),
            "compiler: empty section body rejected");
        Check(Throws(() => DocumentCompiler.CompileWordParagraphs(
                JArray.Parse("[{\"text\":\"x\",\"role\":\"quote\"}]"), true)),
            "compiler: unknown paragraph role rejected");
        // Beyond the compiled bound (fresh segments pass
        // the 36-step plan wall since db0107d26).
        var manySlides = new JArray();
        for (int i = 0; i < PlanLimits.MaxCompiledPlanSteps + 1; i++)
            manySlides.Add(new JObject { ["title"] = "s" + i, ["body"] = "b" });
        Check(Throws(() => DocumentCompiler.CompileDeck(manySlides, 1)),
            "compiler: deck beyond compiled bound rejected, split requested");

        // Title-only / body-only slides check only the placeholder they
        // use (a title-only layout may have no second shape at all).
        var titleOnly = DocumentCompiler.CompileDeck(
            JArray.Parse("[{\"title\":\"T\",\"notes\":\"  \"}]"), 1);
        Eq(1, titleOnly.Count,
            "compiler: whitespace notes compile no notes step");
        var titleChecks = (JArray)titleOnly[0]["checks"];
        Check(titleChecks.OfType<JObject>().All(c =>
                (string)c["placeholder"] == "title"),
            "compiler: title-only slide checks title placeholder only");
        var bodyOnly = DocumentCompiler.CompileDeck(
            JArray.Parse("[{\"title\":\" \",\"body\":\"B\"}]"), 1);
        Eq("", (string)bodyOnly[0]["args"]["title"],
            "compiler: whitespace title normalized to empty");
        Check(((JArray)bodyOnly[0]["checks"]).OfType<JObject>().All(c =>
                (string)c["placeholder"] == "body"),
            "compiler: body-only slide checks body placeholder only");
        Check(Throws(() => DocumentCompiler.CompileDeck(
                new JArray(new JObject
                {
                    ["title"] = "t", ["body"] = new string('x', 10001)
                }), 1)),
            "compiler: body beyond native text-check bound rejected");
        // Journal age cap also drops far-future entries.
        var future = ChangeJournalStore.ApplyCaps(
            new List<JournalEntry>
            {
                ExcelEntry("future", now.AddDays(30), JournalState.PendingReview),
                ExcelEntry("soon", now.AddHours(12), JournalState.PendingReview)
            }, now);
        Eq(1, future.Count, "journal: far-future entry dropped, skew kept");
        Eq("soon", future[0].Id, "journal: within-skew entry kept");
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }
}
