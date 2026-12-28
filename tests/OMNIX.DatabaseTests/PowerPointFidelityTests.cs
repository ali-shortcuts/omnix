using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Slide-master fidelity + shape/table snapshot-revert pure logic.
// COM capture/restore itself needs real PowerPoint (unproven here);
// these tests pin the decisions the COM adapter executes.
internal static class PowerPointFidelityTests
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

    private static PowerPointFidelity.LayoutCandidate Layout(
        int index, string name, bool title, bool body,
        bool nonText = false, int placeholders = 2)
    {
        return new PowerPointFidelity.LayoutCandidate
        {
            Index = index, Name = name, HasTitle = title, HasBody = body,
            HasNonTextPlaceholder = nonText,
            PlaceholderCount = placeholders
        };
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;

        // --- master fidelity: design system only on the default theme ---
        Check(PowerPointFidelity.ApplyDesignSystem("Office Theme"),
            "ppt-master: default theme gets design system");
        Check(PowerPointFidelity.ApplyDesignSystem(" office "),
            "ppt-master: default theme name trimmed/case-insensitive");
        Check(!PowerPointFidelity.ApplyDesignSystem("Ion Boardroom"),
            "ppt-master: themed deck preserved");
        Check(!PowerPointFidelity.ApplyDesignSystem("شرکت نمونه"),
            "ppt-master: custom master preserved");
        Check(!PowerPointFidelity.ApplyDesignSystem(""),
            "ppt-master: unknown design preserved, never painted over");
        Check(!PowerPointFidelity.ApplyDesignSystem(null),
            "ppt-master: null design preserved");
        Check(PowerPointFidelity.ApplyScriptAlignment("Ion", true),
            "ppt-master: Persian alignment still applied on themed deck");
        Check(!PowerPointFidelity.ApplyScriptAlignment("Ion", false),
            "ppt-master: English keeps master alignment");
        Eq("a, b c", PowerPointFidelity.MapSafe("a; b\nc", 60),
            "ppt-master: map-safe design name");

        // --- text guard line endings (PowerPoint returns \r) ---
        Check(PowerPointFidelity.SameText("a\rb", "a\nb"),
            "ppt-text: CR/LF round-trip equal");
        Check(PowerPointFidelity.SameText("a\r\nb", "a\nb"),
            "ppt-text: CRLF/LF equal");
        Check(PowerPointFidelity.SameText(null, ""),
            "ppt-text: null equals empty");
        Check(!PowerPointFidelity.SameText("a\rb", "a\nc"),
            "ppt-text: real edit still differs");

        // --- custom-layout choice from the neighbour's master ---
        var layouts = new List<PowerPointFidelity.LayoutCandidate>
        {
            Layout(1, "Title Slide", true, false, false, 2),
            Layout(2, "Title and Content", true, true),
            Layout(3, "Section Header", true, false, false, 2),
            Layout(4, "Two Content", true, true, false, 3),
            Layout(5, "Title Only", true, false, false, 1),
            Layout(6, "Blank", false, false, false, 0),
            Layout(7, "Content with Caption", true, true, false, 3),
            Layout(8, "Picture with Caption", true, false, true, 3)
        };
        Eq(2, PowerPointFidelity.ChooseLayout(layouts, true, true),
            "ppt-layout: title+body picks Title and Content");
        Eq(5, PowerPointFidelity.ChooseLayout(layouts, true, false),
            "ppt-layout: title only picks Title Only");
        Eq(6, PowerPointFidelity.ChooseLayout(layouts, false, false),
            "ppt-layout: blank picks Blank");
        Eq(2, PowerPointFidelity.ChooseLayout(layouts, false, true),
            "ppt-layout: body-only still finds a body placeholder");
        var chartFirst = new List<PowerPointFidelity.LayoutCandidate>
        {
            Layout(1, "Chart", true, true, true, 2),
            Layout(2, "Text", true, true)
        };
        Eq(2, PowerPointFidelity.ChooseLayout(chartFirst, true, true),
            "ppt-layout: non-text placeholder layout avoided");
        Eq(0, PowerPointFidelity.ChooseLayout(
                new List<PowerPointFidelity.LayoutCandidate>
                    { Layout(1, "Blank", false, false, false, 0) },
                true, true),
            "ppt-layout: no capable layout returns 0 for fallback");
        Eq(0, PowerPointFidelity.ChooseLayout(null, true, true),
            "ppt-layout: null candidates return 0");

        // --- snapshot classification covers shape/table/slide writes ---
        foreach (string id in new[]
            { "shape.position", "shape.format", "shape.rename",
              "shape.rotate", "shape.visible", "shape.flip_horizontal",
              "text.font", "text.paragraph", "text.bullets",
              "text.autofit", "text.margins", "hyperlink.add",
              "table.cell_format" })
            Eq(PowerPointFidelity.SnapshotNeed.ShapeState,
                PowerPointFidelity.Classify(id),
                "ppt-snapshot: shape state for " + id);
        foreach (string id in new[]
            { "table.add_row", "table.add_column", "table.delete_row",
              "table.delete_column" })
            Eq(PowerPointFidelity.SnapshotNeed.TableState,
                PowerPointFidelity.Classify(id),
                "ppt-snapshot: table state for " + id);
        foreach (string id in new[]
            { "slide.background", "slide.follow_master_background",
              "slide.layout", "slide.hidden", "presentation.size" })
            Eq(PowerPointFidelity.SnapshotNeed.SlideState,
                PowerPointFidelity.Classify(id),
                "ppt-snapshot: slide state for " + id);
        foreach (string id in new[]
            { "shape.textbox", "shape.add", "shape.duplicate", "table.add",
              "line.add", "connector.add", "picture.insert",
              "chart.insert" })
            Eq(PowerPointFidelity.SnapshotNeed.CreatedShape,
                PowerPointFidelity.Classify(id),
                "ppt-snapshot: created shape for " + id);
        Eq(PowerPointFidelity.SnapshotNeed.DeletedShape,
            PowerPointFidelity.Classify("shape.delete"),
            "ppt-snapshot: deleted shape is evidence only");
        Eq(PowerPointFidelity.SnapshotNeed.DeletedSlide,
            PowerPointFidelity.Classify("slide.delete"),
            "ppt-snapshot: deleted slide is evidence only");
        foreach (string id in new[]
            { "animation.fade", "transition.set",
              "section.add", "shape.text", "notes.set", "" })
            Eq(PowerPointFidelity.SnapshotNeed.None,
                PowerPointFidelity.Classify(id),
                "ppt-snapshot: no state snapshot claimed for " + id);

        // --- changed fields are exactly what the args touch ---
        var position = PowerPointFidelity.ShapeChangedFields(
            "shape.position", JObject.Parse("{\"left\":10,\"width\":200}"));
        Eq(2, position.Count, "ppt-fields: position touches two fields");
        Check(position.Contains("Left") && position.Contains("Width"),
            "ppt-fields: position fields named");
        Eq("Top", PowerPointFidelity.ShapeChangedFields("shape.align",
            JObject.Parse("{\"alignment\":\"bottom\"}"))[0],
            "ppt-fields: vertical align touches Top only");
        Eq("Left", PowerPointFidelity.ShapeChangedFields("shape.align",
            JObject.Parse("{\"alignment\":\"center\"}"))[0],
            "ppt-fields: horizontal align touches Left only");
        var format = PowerPointFidelity.ShapeChangedFields("shape.format",
            JObject.Parse("{\"fillColor\":\"#FF0000\",\"bold\":true}"));
        Check(format.Contains("FillType") && format.Contains("FillColorOle")
            && format.Contains("Bold") && !format.Contains("FontSize"),
            "ppt-fields: format fields follow present args");

        // --- expected after-state + guard ---
        var before = new JournalPptShapeState
        {
            Name = "Title 1", Left = 50, Top = 40, Width = 300,
            Height = 80, Rotation = 0, Visible = 1, Bold = 0,
            FontSize = 32, HorizontalFlip = 0
        };
        var after = PowerPointFidelity.ExpectedShapeAfter(before,
            "shape.position", JObject.Parse("{\"left\":120}"));
        Eq(120.0, after.Left, "ppt-guard: expected left from args");
        Eq(50.0, before.Left, "ppt-guard: before state not mutated");
        var changed = PowerPointFidelity.ShapeChangedFields(
            "shape.position", JObject.Parse("{\"left\":120}"));
        var live = PowerPointFidelity.CloneShape(after);
        live.Top = 999; // unrelated later edit must not block revert
        Check(PowerPointFidelity.GuardMatchesShape(
                live, before, after, changed, "shape.position"),
            "ppt-guard: unrelated field edit does not block revert");
        live.Left = 121;
        Check(!PowerPointFidelity.GuardMatchesShape(
                live, before, after, changed, "shape.position"),
            "ppt-guard: user move after apply blocks revert");
        live.Left = 120.4;
        Check(PowerPointFidelity.GuardMatchesShape(
                live, before, after, changed, "shape.position"),
            "ppt-guard: float round-trip slack accepted");

        var fontAfter = PowerPointFidelity.ExpectedShapeAfter(before,
            "shape.format", JObject.Parse("{\"fontSize\":10}"));
        Eq(18.0, fontAfter.FontSize,
            "ppt-guard: shape.format font size expects 18pt clamp");
        var flipAfter = PowerPointFidelity.ExpectedShapeAfter(before,
            "shape.flip_horizontal", new JObject());
        Eq(1, flipAfter.HorizontalFlip, "ppt-guard: flip toggles");
        var unknownBefore = new JournalPptShapeState { Visible = -1 };
        var unknownAfter = PowerPointFidelity.ExpectedShapeAfter(
            unknownBefore, "shape.visible",
            JObject.Parse("{\"visible\":false}"));
        Check(!PowerPointFidelity.GuardMatchesShape(
                new JournalPptShapeState { Visible = -1 },
                unknownBefore, unknownAfter,
                new List<string> { "Visible" }, "shape.visible"),
            "ppt-guard: unknown live value never passes guard");
        // Align/zorder: guard compares against the exact landing
        // state stamped post-apply (db0107); a later user move
        // refuses, a no-op align passes.
        var alignLive = PowerPointFidelity.CloneShape(before);
        alignLive.Left = 200;
        var alignAfter = PowerPointFidelity.CloneShape(before);
        alignAfter.Left = 200;
        Check(PowerPointFidelity.GuardMatchesShape(alignLive, before,
                alignAfter, new List<string> { "Left" }, "shape.align"),
            "ppt-guard: align landed at stamped value");
        alignLive.Left = 500;
        Check(!PowerPointFidelity.GuardMatchesShape(alignLive, before,
                alignAfter, new List<string> { "Left" }, "shape.align"),
            "ppt-guard: align later user move blocks revert");

        // --- slide-state expectation + guard + background restore rule ---
        var slideBefore = new JournalPptSlideState
        {
            LayoutName = "Title and Content", LayoutIndex = 2,
            DesignName = "Ion", FollowMasterBackground = 1,
            BackgroundFillType = 5, Hidden = 0,
            SlideWidth = 960, SlideHeight = 540
        };
        Check(PowerPointFidelity.CanRestoreSlideBackground(slideBefore),
            "ppt-slide: master background restorable");
        var gradient = PowerPointFidelity.CloneSlide(slideBefore);
        gradient.FollowMasterBackground = 0;
        gradient.BackgroundFillType = 3; // gradient
        Check(!PowerPointFidelity.CanRestoreSlideBackground(gradient),
            "ppt-slide: gradient background evidence only");
        var slideAfter = PowerPointFidelity.ExpectedSlideAfter(
            slideBefore, "slide.hidden",
            JObject.Parse("{\"hidden\":true}"));
        Eq(1, slideAfter.Hidden, "ppt-slide: expected hidden");
        Check(PowerPointFidelity.GuardMatchesSlide(
                PowerPointFidelity.CloneSlide(slideAfter), slideAfter,
                PowerPointFidelity.SlideChangedFields("slide.hidden")),
            "ppt-slide: guard matches expected after");
        var slideLive = PowerPointFidelity.CloneSlide(slideAfter);
        slideLive.Hidden = 0;
        Check(!PowerPointFidelity.GuardMatchesSlide(slideLive, slideAfter,
                PowerPointFidelity.SlideChangedFields("slide.hidden")),
            "ppt-slide: user unhide blocks revert");

        // --- table-state expectation + guard ---
        var tableBefore = new JournalPptTableState
        {
            Rows = 2, Columns = 2,
            CellTexts = new List<string> { "a", "b", "c", "d" }
        };
        var addRow = PowerPointFidelity.ExpectedTableAfter(tableBefore,
            "table.add_row", new JObject());
        Eq(3, addRow.Rows, "ppt-table: add_row dimensions");
        Eq("", addRow.CellTexts[4], "ppt-table: added row expected empty");
        var deleteRow = PowerPointFidelity.ExpectedTableAfter(tableBefore,
            "table.delete_row", JObject.Parse("{\"row\":1}"));
        Eq(1, deleteRow.Rows, "ppt-table: delete_row dimensions");
        Eq("c", deleteRow.CellTexts[0],
            "ppt-table: surviving texts after delete_row");
        var deleteColumn = PowerPointFidelity.ExpectedTableAfter(
            tableBefore, "table.delete_column",
            JObject.Parse("{\"column\":2}"));
        Eq("a", deleteColumn.CellTexts[0], "ppt-table: delete_column keeps a");
        Eq("c", deleteColumn.CellTexts[1], "ppt-table: delete_column keeps c");
        Eq(null, PowerPointFidelity.ExpectedTableAfter(tableBefore,
                "table.delete_row", JObject.Parse("{\"row\":9}")),
            "ppt-table: out-of-range delete has no expectation");
        Check(PowerPointFidelity.GuardMatchesTable(
                PowerPointFidelity.CloneTable(deleteRow), deleteRow),
            "ppt-table: guard matches expected after");
        var tableLive = PowerPointFidelity.CloneTable(deleteRow);
        tableLive.CellTexts[0] = "edited";
        Check(!PowerPointFidelity.GuardMatchesTable(tableLive, deleteRow),
            "ppt-table: later cell edit blocks revert");

        // --- created-shape identification ---
        Eq(9, PowerPointFidelity.CreatedShapeId(
                new List<int> { 2, 3 }, new List<int> { 2, 3, 9 }),
            "ppt-created: exactly one new id identified");
        Eq(0, PowerPointFidelity.CreatedShapeId(
                new List<int> { 2 }, new List<int> { 2, 9, 10 }),
            "ppt-created: two new ids never guessed");
        Eq(0, PowerPointFidelity.CreatedShapeId(
                new List<int> { 2 }, new List<int> { 2 }),
            "ppt-created: no new id returns 0");

        // --- partial-failure safety for the new kinds ---
        var shapeSnap = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointShapeState,
            CapabilityId = "shape.position",
            ChangedFields = new List<string> { "Left" },
            ShapeBefore = before, ShapeAfter = after
        };
        Check(!shapeSnap.ForPartialFailure().Truncated,
            "ppt-partial: guarded shape state stays reversible");
        shapeSnap.CapabilityId = "shape.align";
        Check(shapeSnap.ForPartialFailure().Truncated,
            "ppt-partial: align has no exact guard after failure");
        var createdSnap = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointCreatedShape,
            ExistingShapeIds = new List<int> { 2, 3 }
        };
        Check(createdSnap.ForPartialFailure().Truncated,
            "ppt-partial: unstamped created shape not deletable");
        createdSnap.ShapeId = 9;
        createdSnap.SlideId = 42; // shape ids are slide-local
        createdSnap.PptCreatedContentHash = "abc"; // db0507
        Check(!createdSnap.ForPartialFailure().Truncated,
            "ppt-partial: stamped created shape stays reversible");
        var tableSnap = new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointTableState,
            TableBefore = tableBefore, TableAfter = addRow
        };
        Check(!tableSnap.ForPartialFailure().Truncated,
            "ppt-partial: guarded table state stays reversible");
        Check(tableSnap.ForPartialFailure().TableBefore == tableBefore,
            "ppt-partial: state carried into partial copy");

        // --- storage caps mark over-cap table snapshots truncated ---
        var bigTable = new JournalEntry
        {
            Host = "PowerPoint",
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointTableState,
                TableBefore = new JournalPptTableState
                {
                    Rows = 30, Columns = 20,
                    CellTexts = new List<string>(new string[600])
                }
            }
        };
        ChangeJournalStore.Prepare(bigTable);
        Check(bigTable.Snapshot.Truncated && !bigTable.Reversible,
            "ppt-journal: over-cap table snapshot not reversible");
    }
}
