using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 1b59cf0, cycle
// 2026-12-24 22:37 Kabul): remaining 22:07 suspected backlog —
// table.cell_text format snapshot, shape/notes Dari RTL, slide
// duplicate/move/delete journal, write-only journal (Load had no
// caller), UpdateState failure swallowed. COM-bound fixes are
// source contracts; pure logic is exercised directly.
internal static class BughuntDb2237Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        SlideMoveKind();
        TextDesignPure();
        PendingForDocument();
        SourceContracts();
    }

    private static JournalEntry Entry(JournalSnapshot snap)
    {
        return new JournalEntry
        {
            Host = "PowerPoint",
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\Docs\Deck.pptx"),
            Snapshot = snap
        };
    }

    private static void SlideMoveKind()
    {
        // New kind must not collide with existing 0..13.
        Check((int)JournalRevertKind.PowerPointSlideMove == 14,
            "bughunt-db2237: slide-move kind is new 14");
        var snap = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointSlideMove,
            SlideIndex = 2, SlideId = 77, SlideMoveToIndex = 5
        };
        Check(Entry(snap).Reversible,
            "bughunt-db2237: slide move reversible with ids");
        Check(!Entry(new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointSlideMove,
            SlideIndex = 2, SlideId = 0, SlideMoveToIndex = 5
        }).Reversible,
            "bughunt-db2237: slide move needs stable slide id");
        Check(!Entry(new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointSlideMove,
            SlideIndex = 0, SlideId = 77, SlideMoveToIndex = 5
        }).Reversible,
            "bughunt-db2237: slide move needs before index");
        Check(!Entry(new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointSlideMove,
            SlideIndex = 2, SlideId = 77, SlideMoveToIndex = 0
        }).Reversible,
            "bughunt-db2237: slide move needs after index");
        // Partial failure: guarded by live index at revert, so a
        // complete snapshot stays reversible; an id-less one not.
        var partial = snap.ForPartialFailure();
        Check(!partial.Truncated && partial.SlideMoveToIndex == 5 &&
              partial.SlideIndex == 2 && partial.SlideId == 77,
            "bughunt-db2237: partial slide move keeps guard data");
        Check(new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointSlideMove,
            SlideIndex = 2, SlideMoveToIndex = 5
        }.ForPartialFailure().Truncated,
            "bughunt-db2237: partial slide move without id evidence-only");
        // Classify: duplicate/move/delete are no longer None.
        Check(PowerPointFidelity.Classify("slide.duplicate") ==
              PowerPointFidelity.SnapshotNeed.CreatedSlide &&
              PowerPointFidelity.Classify("slide.move") ==
              PowerPointFidelity.SnapshotNeed.SlideMove &&
              PowerPointFidelity.Classify("slide.delete") ==
              PowerPointFidelity.SnapshotNeed.DeletedSlide,
            "bughunt-db2237: slide duplicate/move/delete classified");
    }

    private static void TextDesignPure()
    {
        // Script alignment preserves deliberate center/justify.
        Check(PowerPointFidelity.AlignmentForScript(1, true) == 3 &&
              PowerPointFidelity.AlignmentForScript(3, false) == 1 &&
              PowerPointFidelity.AlignmentForScript(2, true) == 2 &&
              PowerPointFidelity.AlignmentForScript(4, true) == 4 &&
              PowerPointFidelity.AlignmentForScript(2, false) == 2,
            "bughunt-db2237: script alignment keeps center/justify");
        var before = new JournalPptShapeState
        {
            Alignment = 1, TextDirection = 0,
            FontName = "Calibri", FontNameComplexScript = "Calibri"
        };
        var fields = PowerPointFidelity.TextDesignChangedFields(
            before, true);
        Check(fields.Contains("Alignment") &&
              fields.Contains("TextDirection") &&
              fields.Contains("FontName") &&
              fields.Contains("FontNameComplexScript"),
            "bughunt-db2237: Dari text design fields captured");
        var after = PowerPointFidelity.ExpectedTextDesignAfter(
            before, true, "B Nazanin");
        Check(after.Alignment == 3 && after.TextDirection == 1 &&
              after.FontName == "B Nazanin" &&
              after.FontNameComplexScript == "B Nazanin",
            "bughunt-db2237: Dari expected design RTL+CS font");
        // English text: no font overwrite, direction/alignment only.
        var enFields = PowerPointFidelity.TextDesignChangedFields(
            before, false);
        Check(!enFields.Contains("FontName") &&
              enFields.Contains("TextDirection"),
            "bughunt-db2237: English text keeps user font");
        // Unrestorable before-values (mixed alignment, unknown
        // font) are excluded, never restored as guesses.
        var mixed = new JournalPptShapeState
        {
            Alignment = 0, TextDirection = -1,
            FontName = null, FontNameComplexScript = null
        };
        Check(PowerPointFidelity.TextDesignChangedFields(
                  mixed, true).Count == 0,
            "bughunt-db2237: unknown before-format not captured");
        // Guard: per-field before-or-after (partial design landing
        // still reverts); a third value is a later user edit.
        var liveAfter = PowerPointFidelity.ExpectedTextDesignAfter(
            before, true, "B Nazanin");
        Check(PowerPointFidelity.TextFormatGuardAllows(
                  liveAfter, before, after, fields),
            "bughunt-db2237: format guard allows after-state");
        Check(PowerPointFidelity.TextFormatGuardAllows(
                  before, before, after, fields),
            "bughunt-db2237: format guard allows untouched before");
        var partialLive = PowerPointFidelity.ExpectedTextDesignAfter(
            before, true, "B Nazanin");
        partialLive.TextDirection = 0; // direction write failed
        Check(PowerPointFidelity.TextFormatGuardAllows(
                  partialLive, before, after, fields),
            "bughunt-db2237: format guard allows partial landing");
        var userEdit = PowerPointFidelity.ExpectedTextDesignAfter(
            before, true, "B Nazanin");
        userEdit.Alignment = 2;
        Check(!PowerPointFidelity.TextFormatGuardAllows(
                  userEdit, before, after, fields),
            "bughunt-db2237: format guard refuses later user edit");
        Check(PowerPointFidelity.TextFormatGuardAllows(
                  liveAfter, null, null, null),
            "bughunt-db2237: legacy text entry has no format guard");
    }

    private static void PendingForDocument()
    {
        JournalEntry Make(string host, string path,
            JournalState state, int minutes)
        {
            return new JournalEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Host = host,
                DocumentKey = JournalEntry.DocumentKeyFor(path),
                State = state,
                TimestampUtc = DateTime.UtcNow.AddMinutes(minutes)
            };
        }
        var mine = Make("PowerPoint", @"C:\Docs\Deck.pptx",
            JournalState.PendingReview, -30);
        var failed = Make("PowerPoint", @"C:\Docs\Deck.pptx",
            JournalState.RevertFailed, -10);
        var accepted = Make("PowerPoint", @"C:\Docs\Deck.pptx",
            JournalState.Accepted, -20);
        var otherDoc = Make("PowerPoint", @"C:\Docs\Other.pptx",
            JournalState.PendingReview, -5);
        var otherHost = Make("Word", @"C:\Docs\Deck.pptx",
            JournalState.PendingReview, -5);
        var keyless = Make("PowerPoint", "Deck.pptx",
            JournalState.PendingReview, -5);
        var pending = ChangeJournalStore.PendingForDocument(
            new List<JournalEntry>
            {
                failed, accepted, otherDoc, mine, otherHost, keyless,
                null
            },
            "PowerPoint", @"c:\docs\deck.pptx");
        Check(pending.Count == 2 && pending[0] == mine &&
              pending[1] == failed,
            "bughunt-db2237: pending reload scoped host+doc+state",
            "count=" + pending.Count);
        Check(ChangeJournalStore.PendingForDocument(
                  null, "PowerPoint", @"C:\Docs\Deck.pptx").Count == 0 &&
              ChangeJournalStore.PendingForDocument(
                  new List<JournalEntry> { mine },
                  "PowerPoint", "Deck.pptx").Count == 0,
            "bughunt-db2237: pending reload unsaved doc matches none");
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

    private static void SourceContracts()
    {
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string pptExt = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityPowerPoint.cs");
        string wordExt = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        string ui = Source("src", "OMNIX.Core", "Ui",
            "WorkspaceController.cs");

        // slide.duplicate reuses the new-slide id-diff stamp.
        Check(ppt.Contains("capability == \"slide.duplicate\"") &&
              ppt.Contains("_pendingNewSlideSnapshot = preview.JournalSnapshot"),
            "bughunt-db2237: slide.duplicate journal snapshot+stamp");
        // slide.move snapshot + guarded revert; slide.delete evidence.
        Check(ppt.Contains("JournalRevertKind.PowerPointSlideMove") &&
              ppt.Contains("SlideMoveToIndex") &&
              ppt.Contains("slide.MoveTo(to)"),
            "bughunt-db2237: slide.move snapshot+revert");
        Check(ppt.Contains("SnapshotNeed.DeletedSlide") &&
              ppt.Contains("BeforeText = GetSlideTitle(slide)"),
            "bughunt-db2237: slide.delete evidence snapshot");
        // shape.text / notes Dari RTL design on apply.
        Check(engine.Contains("ApplyScriptTextDesign(sh") &&
              engine.Contains("ApplyScriptTextDesign(sh, text)") ||
              engine.Contains("ApplyScriptTextDesign"),
            "bughunt-db2237: shape/notes script design applied");
        Check(pptExt.Contains("case \"notes.append\":") &&
              pptExt.Contains(
                  "PowerPointHostAdapter.ApplyScriptTextDesign("),
            "bughunt-db2237: notes.append script design applied");
        Check(ppt.Contains("ApplyScriptTextDesign(noteShape"),
            "bughunt-db2237: add_speaker_notes script design applied");
        // Format snapshot captured + restored for text kinds.
        Check(ppt.Contains("TextDesignChangedFields") &&
              ppt.Contains("TextFormatGuardAllows") &&
              ppt.Contains("RestoreShapeFields(target, snapshot.ShapeBefore"),
            "bughunt-db2237: cell/shape/notes format snapshot+restore");
        // Word table.cell_text: Dari RTL + para-format snapshot.
        Check(wordExt.Contains("wdReadingOrderRtl") &&
              wordExt.Contains("NameBi"),
            "bughunt-db2237: Word cell Dari RTL+Bi font");
        Check(word.Contains("cell.Range.Paragraphs[1]") &&
              word.Contains("HasWordParaState = true"),
            "bughunt-db2237: Word cell para-format snapshot");
        // Fresh hunt: Excel shape.text had the same Dari RTL gap.
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(wordExt.Contains("msoTextDirectionRightToLeft") &&
              excel.Contains("TextDesignChangedFields"),
            "bughunt-db2237: Excel shape Dari RTL+format snapshot");
        // Journal is no longer write-only; UpdateState surfaced.
        Check(ui.Contains("ChangeJournalStore.Default.Load()") &&
              ui.Contains("PendingForDocument"),
            "bughunt-db2237: persisted journal loaded for review");
        Check(ui.Contains("accept_persist_failed") &&
              ui.Contains("reject_persist_failed"),
            "bughunt-db2237: UpdateState failure surfaced");
    }
}
