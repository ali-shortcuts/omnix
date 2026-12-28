using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// db0537d26 (2026-12-26 05:37 Kabul, database lane):
// backlog (1) BughuntDb0337 HunterFindings NRE: the
// journal total-cell-chars cap (MaxSnapshotCellChars)
// nulls Cells/AfterCells after the per-list cap, so the
// old test dereferenced null — code right, test stale.
// backlog (2) MarkApplying journal seam: a throw before
// Apply was labelled apply_failed (and retried) though
// no write was attempted, same class as the pre-write
// seam fixed in db0507d26. Fresh: folded (ZWNJ/space)
// collision with the reference-lists sheet escaped the
// exact-match check, leaving two indistinguishable
// sheets. COM unprovable here.
internal static class BughuntDb0537d26Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        JournalCaps();
        MarkApplyingSeam();
        ListsSheetFoldedCollision();
    }

    private static void JournalCaps()
    {
        // Per-list cap alone (small values, under the total
        // budget): count capped, truncated, values kept.
        var small = new JournalEntry
        {
            Id = "after-cap-small",
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                AfterCells = Enumerable.Range(
                        0, ChangeJournalStore.MaxSnapshotCells + 10)
                    .Select(i => new JournalCellSnapshot
                    {
                        Row = i + 1, Col = 1, Kind = "text",
                        Value = "y"
                    }).ToList()
            }
        };
        ChangeJournalStore.Prepare(small);
        Check(small.Snapshot.AfterCells != null &&
              small.Snapshot.AfterCells.Count ==
                  ChangeJournalStore.MaxSnapshotCells &&
              small.Snapshot.Truncated,
            "db0537d26: journal AfterCells per-list cap");
        // Over the total budget (the old db0337 shape):
        // lists dropped as evidence-only, never a partial
        // revert, and no null dereference for callers that
        // check Truncated first.
        var huge = new JournalEntry
        {
            Id = "after-cap-huge",
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                AfterCells = Enumerable.Range(
                        0, ChangeJournalStore.MaxSnapshotCells + 10)
                    .Select(i => new JournalCellSnapshot
                    {
                        Row = i + 1, Col = 1, Kind = "text",
                        Value = new string('y',
                            ChangeJournalStore.MaxCellValueChars + 100)
                    }).ToList()
            }
        };
        ChangeJournalStore.Prepare(huge);
        Check(huge.Snapshot.Truncated &&
              huge.Snapshot.AfterCells == null &&
              huge.Snapshot.Cells == null,
            "db0537d26: journal total-cell-chars cap drops lists");
    }

    private static CompiledStage Stage(string tool)
    {
        return new CompiledStage
        { Id = "s1", Description = "table", Tool = tool };
    }

    private static void MarkApplyingSeam()
    {
        // MarkApplying (plan checkpoint/journal) throws
        // before Apply: no write attempted, so rejected —
        // for replay-safe and creation stages alike, and
        // Apply must never run.
        foreach (string tool in new[]
                 { "write_to_cell", "create_data_table" })
        {
            int applies = 0;
            var ends = new List<string>();
            var result = new StageRunner
            {
                MarkApplying = () =>
                { throw new InvalidOperationException("checkpoint io"); },
                Apply = s => { applies++; },
                OnStageEnd = (s, ms, outcome) => ends.Add(outcome)
            }.RunAsync(new List<CompiledStage> { Stage(tool) })
                .GetAwaiter().GetResult();
            Check(result.Outcome == StageRunOutcome.Rejected &&
                  result.Attempted == 0 && applies == 0 &&
                  !result.FailedStageMayHaveApplied &&
                  ends.Count == 1 && ends[0] == "rejected",
                "db0537d26: MarkApplying throw rejected: " + tool,
                result.Outcome + " attempted=" + result.Attempted +
                " applies=" + applies);
        }
        // MarkApplying throws on the retry, after a real
        // apply throw: the first write may have landed, so
        // apply_failed + may-have-applied stays exact.
        int marks = 0;
        var retry = new StageRunner
        {
            MarkApplying = () =>
            {
                if (++marks > 1)
                    throw new InvalidOperationException("checkpoint io");
            },
            Apply = s =>
            { throw new InvalidOperationException("COM busy"); }
        }.RunAsync(new List<CompiledStage> { Stage("write_to_cell") })
            .GetAwaiter().GetResult();
        Check(retry.Outcome == StageRunOutcome.ApplyFailed &&
              retry.Attempted == 1 &&
              retry.FailedStageMayHaveApplied &&
              retry.Failure.Contains("checkpoint io") &&
              retry.Failure.Contains("COM busy"),
            "db0537d26: retry MarkApplying throw keeps apply_failed",
            retry.Outcome + " " + retry.Failure);
        // Repair-phase MarkApplying throw: stage already
        // applied; warning-continue, next stage still runs.
        int repairMarks = 0;
        var s2 = new CompiledStage
        { Id = "s2", Description = "next", Tool = "write_to_cell" };
        var repair = new StageRunner
        {
            MarkApplying = () =>
            {
                if (++repairMarks == 2)
                    throw new InvalidOperationException("checkpoint io");
            },
            Apply = s => { },
            Verify = s => Task.FromResult(
                s.Id == "s1" ? "POSTCONDITIONS FAILED x"
                             : "POSTCONDITIONS PASSED")
        }.RunAsync(new List<CompiledStage>
            { Stage("write_to_cell"), s2 })
            .GetAwaiter().GetResult();
        Check(repair.Outcome == StageRunOutcome.Completed &&
              repair.Completed == 2 && repair.Warnings.Count == 1 &&
              repair.Verified == 1,
            "db0537d26: repair MarkApplying throw warns, continues",
            repair.Outcome + " completed=" + repair.Completed);
    }

    private static void ListsSheetFoldedCollision()
    {
        // فهرست ها (space) beside OMNIX's فهرست‌ها (ZWNJ):
        // folded-duplicate sheets are refused between
        // entities; the reference-lists sheet must refuse
        // the same indistinguishable collision.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"فهرست ها\",\"title\":\"اجناس\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"نام\"," +
            "\"type\":\"text\",\"required\":true}]}]}",
            out errors);
        Check(spec == null && errors.Any(
                  e => e.Contains("reference-lists")),
            "db0537d26: folded lists-sheet collision rejected",
            string.Join("; ", errors));
        // Summary sheet folded-colliding with lists too.
        var summary = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"اجناس\",\"title\":\"اجناس\"," +
            "\"fields\":[{\"key\":\"name\",\"label\":\"نام\"," +
            "\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"," +
            "\"total\":true}]}]," +
            "\"summary\":{\"sheet\":\"فهرست ها\",\"title\":\"گزارش\"," +
            "\"metrics\":[{\"label\":\"مجموع\",\"entity\":\"items\"," +
            "\"aggregate\":\"sum\",\"field\":\"qty\"}]}}",
            out errors);
        Check(summary == null && errors.Any(
                  e => e.Contains("reference-lists")),
            "db0537d26: summary folded lists collision rejected",
            string.Join("; ", errors));
    }
}
