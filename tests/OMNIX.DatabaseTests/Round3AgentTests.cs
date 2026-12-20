using System;
using System.Collections.Generic;
using OMNIX.Core.Agent;
using OMNIX.Core.Tools;

// Round 3 agent-loop/tools regression tests. Pure-logic types only
// (Tools, ChangeJournal, VisualLoop, QuickActions are compiled into this
// test project); ExecutionPlan/ToolExecutor/COM paths are not.
public static class Round3AgentTests
{
    public static void Run(System.Action<bool, string> check)
    {
        // --- ToolNames.Normalize: case-insensitive canonical spelling ---
        check(ToolNames.Normalize("Write_To_Cell") == ToolNames.WriteToCell,
            "round3: normalize case-insensitive tool name");
        check(ToolNames.Normalize("functions.Write-To-Cell") == ToolNames.WriteToCell,
            "round3: normalize namespaced hyphenated tool name");
        check(!ToolNames.IsWhitelisted(ToolNames.Normalize("delete_everything")),
            "round3: normalize never expands whitelist");

        // --- AgentModePolicy.Parse: numeric tags must not become Edit ---
        check(AgentModePolicy.Parse("2") == AgentMode.Plan,
            "round3: numeric mode tag is not Edit");
        check(AgentModePolicy.Parse(" edit ") == AgentMode.Edit,
            "round3: named Edit mode parses");
        check(AgentModePolicy.Parse("Ask") == AgentMode.Ask,
            "round3: named Ask mode parses");
        check(AgentModePolicy.Parse("garbage") == AgentMode.Plan,
            "round3: unknown mode falls back to Plan");

        // --- SkillGateState: malformed requirement must not throw ---
        var gate = new SkillGateState();
        var malformed = new SkillRequirement
        {
            ToolName = ToolNames.BuildDatabase,
            PreferredId = "excel-database",
            AcceptableIds = null
        };
        check(!gate.IsSatisfied(malformed),
            "round3: null AcceptableIds is not satisfied");
        check(gate.LoadedAcceptable(malformed) == null,
            "round3: null AcceptableIds loads nothing");

        // --- ToolCallParser: native \uXXXX escapes decode (Dari text) ---
        var parsed = ToolCallParser.Parse(
            "[write_to_cell(sheet='S', address='A1', value='\\u0633\\u0644\\u0627\\u0645')]");
        check(parsed != null && parsed.Name == ToolNames.WriteToCell &&
              parsed.ArgumentsJson.Contains("سلام"),
            "round3: native unicode escapes decode to Dari");

        // --- ChangeJournal state machine: Accepted is terminal ---
        var accepted = new JournalEntry { State = JournalState.PendingReview };
        check(accepted.Accept(), "round3: accept pending entry");
        accepted.MarkRejected(true, null);
        check(accepted.State == JournalState.Accepted,
            "round3: accepted entry cannot later be marked rejected");

        // --- ChangeJournalStore.Cap: surrogate-safe ---
        string capped = ChangeJournalStore.Cap("ab\uD83D\uDE00cd", 3);
        check(capped.Length == 3 && capped[2] == '…',
            "round3: cap never leaves a lone surrogate");

        // --- Prepare: capped snapshot payload disables revert ---
        var cellEntry = new JournalEntry
        {
            Id = "round3-cell",
            TimestampUtc = DateTime.UtcNow,
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                Sheet = "S",
                Address = "A1",
                Cells = new List<JournalCellSnapshot>
                {
                    new JournalCellSnapshot
                    {
                        Row = 1, Col = 1, Kind = "text",
                        Value = new string('x', ChangeJournalStore.MaxCellValueChars + 10)
                    }
                }
            }
        };
        ChangeJournalStore.Prepare(cellEntry);
        check(cellEntry.Snapshot.Truncated && !cellEntry.Reversible,
            "round3: over-cap cell value marks snapshot truncated");

        var textEntry = new JournalEntry
        {
            Id = "round3-text",
            TimestampUtc = DateTime.UtcNow,
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.WordRangeText,
                BeforeText = new string('y', 20001),
                AfterText = "new"
            }
        };
        ChangeJournalStore.Prepare(textEntry);
        check(textEntry.Snapshot.Truncated && !textEntry.Reversible,
            "round3: over-cap before-text marks snapshot truncated");

        // --- WriteTargeting: malformed args never throw or invent targets ---
        var badCapability = WriteTargeting.Derive("Excel",
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":{\"x\":1},\"args\":{\"sheet\":\"Data\",\"address\":\"A1\"}}");
        check(badCapability.Citations.Count == 1 &&
              badCapability.Citations[0].Sheet == "Data",
            "round3: non-string capability does not crash targeting");
        var badSlide = WriteTargeting.Derive("PowerPoint",
            ToolNames.AddSpeakerNotes, "{\"slide\":-1,\"notes\":\"hi\"}");
        check(badSlide.Citations.Count == 0,
            "round3: negative slide invents no citation");
        var badParagraph = WriteTargeting.Derive("Word",
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"paragraph.write\",\"args\":{\"paragraph\":\"abc\"}}");
        check(badParagraph.Citations.Count == 0,
            "round3: non-numeric paragraph invents no citation");
        var badSheet = WriteTargeting.Derive("Excel", ToolNames.WriteToCell,
            "{\"sheet\":{\"x\":1},\"address\":\"A1\"}");
        check(badSheet.Citations.Count == 0,
            "round3: object sheet invents no citation");

        // --- VisualLoop clipboard: unrestorable beats wasEmpty ---
        var clipboard = VisualLoop.DecideClipboardCapture(
            true, true, 0, 1, false);
        check(!clipboard.MayCapture,
            "round3: unrestorable clipboard format blocks capture even if empty");

        // --- VisualLoop structural merge: bounded + null-safe ---
        var manyShapes = new VisualLoop.StructuralLayout();
        for (int i = 0; i < 500; i++)
            manyShapes.Shapes.Add(new VisualLoop.LayoutShape
            {
                Left = i * 10, Top = 0, Width = 5, Height = 5, TextChars = 1
            });
        var merged = VisualLoop.MergeStructural(manyShapes,
            new VisualLoop.StructuralLayout());
        check(merged.Shapes.Count == 200,
            "round3: merged shapes are bounded for the overlap scan");
        var nullLists = new VisualLoop.StructuralLayout
        {
            Columns = null, RowHeightsPt = null, Shapes = null,
            TableColumns = null
        };
        var mergedNull = VisualLoop.MergeStructural(nullLists,
            new VisualLoop.StructuralLayout());
        check(mergedNull != null && mergedNull.Shapes.Count == 0,
            "round3: merge tolerates null layout lists");
        var report = VisualLoop.StructuralCheck(new VisualLoop.StructuralLayout
        {
            Columns = null, RowHeightsPt = null, Shapes = null,
            TableColumns = null
        }, false);
        check(report != null && report.Score == 100,
            "round3: structural check tolerates null layout lists");

        // --- VisualLoop print area: overflow-safe ---
        check(VisualLoop.PrintAreaColumnCount("$A$1:$F$20") == 6,
            "round3: print area column span");
        check(VisualLoop.PrintAreaColumnCount("$A$1:$ZZZZZZZZ$20") == 0,
            "round3: absurd print-area column is unknown, not overflow");

        // --- QuickActions host parsing: whitespace must not mean Excel ---
        check(QuickActions.ParseHost(" Word ") == QuickActionHost.Word,
            "round3: padded Word host parses as Word");
        check(QuickActions.ParseHost(" powerpoint") == QuickActionHost.PowerPoint,
            "round3: padded PowerPoint host parses as PowerPoint");
        check(QuickActions.ParseHost(null) == QuickActionHost.Excel,
            "round3: unknown host defaults to Excel chips");
        var chips = QuickActions.For(QuickActionHost.Excel, true, true);
        check(chips.Count > 0 && chips.Count <= QuickActions.MaxChips &&
              chips[0].NeedsSelection,
            "round3: selection chips first and capped");
    }
}
