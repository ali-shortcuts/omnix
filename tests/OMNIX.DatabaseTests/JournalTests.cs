using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        Eq(ChangeJournalStore.MaxSnapshotCells, big.Snapshot.Cells.Count,
            "journal: snapshot cells capped");
        Check(big.Snapshot.Truncated && !big.Reversible,
            "journal: over-cap snapshot marked truncated");
        Check(big.Snapshot.Cells[0].Value.Length <= ChangeJournalStore.MaxCellValueChars + 1,
            "journal: cell value capped");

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
        Check(capped.All(e => e.Id != "old"), "journal: age cap drops old entry");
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
        Eq("Slide 3", slide.Label, "targeting: slide label");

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
    }
}
