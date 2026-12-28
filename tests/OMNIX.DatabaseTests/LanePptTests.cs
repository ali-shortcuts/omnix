using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// PowerPoint expansion lane (v0.2): pure validation, journal
// classification/guard logic and source contracts for the 24
// capabilities added after the 55-capability audit (79 PowerPoint,
// 240 total). COM apply/read-back itself needs real PowerPoint and
// remains unproven here; these tests pin every decision the COM layer
// executes plus the registry/preview/journal wiring in source.
internal static class LanePptTests
{
    private static Action<bool, string> _check;

    private static void Check(bool condition, string name)
    {
        _check(condition, name);
    }

    private static bool Ok(Action action)
    {
        try { action(); return true; }
        catch (ArgumentException) { return false; }
    }

    private static JObject Args(string json)
    {
        return JObject.Parse(json);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "src",
                    "OMNIX.Core", "Context",
                    "OfficeCapabilityPowerPoint.cs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;

        // --- fa RTL / en LTR direction resolution ---
        Check(PowerPointFidelity.ResolveDirection("auto", "سلام دنیا") == "rtl",
            "lane-ppt: auto direction Persian is rtl");
        Check(PowerPointFidelity.ResolveDirection("auto", "Hello class") == "ltr",
            "lane-ppt: auto direction English is ltr");
        Check(PowerPointFidelity.ResolveDirection("auto", "۱۲۳ ؟!") == "ltr",
            "lane-ppt: auto direction digits/punctuation never guess rtl");
        Check(PowerPointFidelity.ResolveDirection("rtl", "Hello") == "rtl",
            "lane-ppt: explicit rtl wins over English text");
        Check(PowerPointFidelity.ResolveDirection("ltr", "سلام") == "ltr",
            "lane-ppt: explicit ltr wins over Persian text");
        Check(!Ok(() => PowerPointFidelity.ResolveDirection("sideways", "x")),
            "lane-ppt: unknown direction refused");
        Check(PowerPointFidelity.DirectionArg(Args("{}")) == "auto",
            "lane-ppt: direction defaults to auto");
        Check(!Ok(() => PowerPointFidelity.DirectionArg(
                Args("{\"direction\":\"vertical\"}"))),
            "lane-ppt: vertical direction refused");

        // --- whitelists ---
        foreach (string type in new[] { "rectangle", "ellipse", "line",
                 "roundedRectangle", "arrow", "triangle", "diamond",
                 "pentagon", "hexagon", "octagon", "heart", "cloud",
                 "sun", "moon", "chevron", "cube", "cylinder", "donut",
                 "parallelogram", "trapezoid", "cross", "leftArrow",
                 "upArrow", "downArrow" })
            Check(Ok(() => PowerPointFidelity.ValidateAutoShapeType(type)),
                "lane-ppt: autoshape allowed " + type);
        Check(!Ok(() => PowerPointFidelity.ValidateAutoShapeType("freeform")),
            "lane-ppt: freeform autoshape refused");
        Check(!Ok(() => PowerPointFidelity.ValidateAutoShapeType("smartart")),
            "lane-ppt: smartart autoshape refused");
        foreach (string effect in new[] { "fade", "appear", "fly", "wipe",
                 "blinds", "checkerboard", "split", "spin", "growShrink",
                 "teeter" })
            Check(Ok(() => PowerPointFidelity.ValidateAnimationEffect(effect)),
                "lane-ppt: animation allowed " + effect);
        Check(!Ok(() => PowerPointFidelity.ValidateAnimationEffect("motionPath")),
            "lane-ppt: motion-path animation refused");
        Check(PowerPointFidelity.ValidateAnimationTrigger(null) == "after",
            "lane-ppt: animation trigger defaults to after");
        Check(!Ok(() => PowerPointFidelity.ValidateAnimationTrigger("hover")),
            "lane-ppt: hover trigger refused");
        foreach (string type in new[] { "none", "fade", "push", "wipe",
                 "split", "blinds", "checkerboard", "cover", "dissolve" })
            Check(Ok(() => PowerPointFidelity.ValidateTransitionType(type)),
                "lane-ppt: transition allowed " + type);
        Check(!Ok(() => PowerPointFidelity.ValidateTransitionType("morph")),
            "lane-ppt: morph transition refused (shape matching unproven)");
        Check(PowerPointFidelity.ChartTypeValue("column") == 53 &&
              PowerPointFidelity.ChartTypeValue("bar") == 57 &&
              PowerPointFidelity.ChartTypeValue("line") == 4 &&
              PowerPointFidelity.ChartTypeValue("pie") == 5 &&
              PowerPointFidelity.ChartTypeValue("area") == 1,
            "lane-ppt: chart type values are the XlChartType constants");
        Check(!Ok(() => PowerPointFidelity.ChartTypeValue("scatter")),
            "lane-ppt: scatter chart type refused");
        Check(PowerPointFidelity.LegendPositionValue("bottom") == -4107 &&
              PowerPointFidelity.LegendPositionValue("right") == -4152,
            "lane-ppt: legend position values are XlLegendPosition constants");
        Check(!Ok(() => PowerPointFidelity.LegendPositionValue("corner")),
            "lane-ppt: corner legend position refused");

        // --- group / merge / banding / crop validation ---
        Check(PowerPointFidelity.ValidateGroupShapes(
                Args("{\"shapes\":[\"Title 1\",2]}")).Length == 2,
            "lane-ppt: group accepts name+index shapes");
        Check(!Ok(() => PowerPointFidelity.ValidateGroupShapes(
                Args("{\"shapes\":[\"only\"]}"))),
            "lane-ppt: group of one refused");
        Check(!Ok(() => PowerPointFidelity.ValidateGroupShapes(
                Args("{\"shapes\":[\"a\",\"A\"]}"))),
            "lane-ppt: group duplicate shape refused");
        Check(!Ok(() => PowerPointFidelity.ValidateGroupShapes(
                Args("{\"shapes\":[0,1]}"))),
            "lane-ppt: group zero index refused");
        // Non-name/index tokens must not stringify into a "name".
        foreach (string bad in new[]
            { "{\"shapes\":[true,2]}", "{\"shapes\":[1.5,2]}",
              "{\"shapes\":[{\"x\":1},2]}", "{\"shapes\":[[1],2]}",
              "{\"shapes\":[null,2]}" })
            Check(!Ok(() => PowerPointFidelity.ValidateGroupShapes(
                    Args(bad))),
                "lane-ppt: group non-name/index entry refused " + bad);
        int[] rect = PowerPointFidelity.ValidateMergeRectangle(
            Args("{\"startRow\":1,\"startColumn\":2,\"endRow\":3,\"endColumn\":4}"));
        Check(rect[0] == 1 && rect[1] == 2 && rect[2] == 3 && rect[3] == 4,
            "lane-ppt: merge rectangle parsed");
        Check(!Ok(() => PowerPointFidelity.ValidateMergeRectangle(
                Args("{\"startRow\":2,\"startColumn\":2,\"endRow\":2,\"endColumn\":2}"))),
            "lane-ppt: merging one cell refused");
        Check(!Ok(() => PowerPointFidelity.ValidateMergeRectangle(
                Args("{\"startRow\":3,\"startColumn\":1,\"endRow\":1,\"endColumn\":2}"))),
            "lane-ppt: reversed merge rectangle refused");
        Check(Ok(() => PowerPointFidelity.ValidateBandingArgs(
                Args("{\"horizontal\":true}"))),
            "lane-ppt: banding with one flag accepted");
        Check(!Ok(() => PowerPointFidelity.ValidateBandingArgs(Args("{}"))),
            "lane-ppt: banding with no flag refused");
        Check(!Ok(() => PowerPointFidelity.ValidateBandingArgs(
                Args("{\"horizontal\":\"yes\"}"))),
            "lane-ppt: banding non-boolean refused");
        // Regression: every flag is validated, not just the first
        // valid one (a later invalid flag used to throw at apply
        // after earlier flags were already written).
        Check(!Ok(() => PowerPointFidelity.ValidateBandingArgs(
                Args("{\"horizontal\":true,\"vertical\":\"yes\"}"))),
            "lane-ppt: banding later invalid flag refused pre-confirmation");
        Check(Ok(() => PowerPointFidelity.ValidateBandingArgs(
                Args("{\"horizontal\":true,\"vertical\":false," +
                     "\"lastColumn\":true}"))),
            "lane-ppt: banding multiple valid flags accepted");
        Check(Ok(() => PowerPointFidelity.ValidateCropArgs(
                Args("{\"left\":10}"))),
            "lane-ppt: crop one edge accepted");
        Check(!Ok(() => PowerPointFidelity.ValidateCropArgs(Args("{}"))),
            "lane-ppt: crop with no edge refused");
        Check(!Ok(() => PowerPointFidelity.ValidateCropArgs(
                Args("{\"left\":-5}"))),
            "lane-ppt: negative crop refused");
        Check(PowerPointFidelity.ValidateBoundedName("  بخش یک ", "name", 255)
                == "بخش یک",
            "lane-ppt: Persian section name accepted and trimmed");
        Check(!Ok(() => PowerPointFidelity.ValidateBoundedName("", "name", 255)),
            "lane-ppt: empty name refused");
        Check(!Ok(() => PowerPointFidelity.ValidateBoundedName(
                "a\u0001b", "name", 255)),
            "lane-ppt: control character in name refused");
        Check(!Ok(() => PowerPointFidelity.ValidateBoundedName(
                "a\u202Eb", "name", 255)),
            "lane-ppt: bidi override in name refused");
        // Plain-text guard: structural controls / bidi spoofing out,
        // tab/line breaks and Dari ZWNJ stay legal.
        Check(Ok(() => PowerPointFidelity.ValidatePlainText(
                "می‌شود\nline two\tend", "text")),
            "lane-ppt: plain Dari multi-line text accepted");
        foreach (string bad in new[] { "a\u0013b", "a\u0007b",
                 "a\u202Eb", "a\u2066b", "a\uFEFFb" })
            Check(!Ok(() => PowerPointFidelity.ValidatePlainText(
                    bad, "text")),
                "lane-ppt: plain-text injection refused");
        Check(!Ok(() => PowerPointFidelity.AppendNotesText(
                "old", "new\u202Eevil")),
            "lane-ppt: notes append bidi override refused");

        // --- notes append composition ---
        Check(PowerPointFidelity.AppendNotesText("", "یادداشت") == "یادداشت",
            "lane-ppt: append to empty notes");
        Check(PowerPointFidelity.AppendNotesText("first", "second")
                == "first\nsecond",
            "lane-ppt: append starts a new line");
        Check(PowerPointFidelity.AppendNotesText("first\n", "second")
                == "first\nsecond",
            "lane-ppt: append after line break adds no blank line");
        Check(!Ok(() => PowerPointFidelity.AppendNotesText("x", "")),
            "lane-ppt: append empty text refused");

        // --- journal classification ---
        foreach (string cap in new[] { "shape.alt_text", "picture.crop",
                 "text.direction", "chart.title", "chart.legend",
                 "chart.type", "chart.data_labels" })
            Check(PowerPointFidelity.Classify(cap) ==
                  PowerPointFidelity.SnapshotNeed.ShapeState,
                "lane-ppt: classify shape-state " + cap);
        foreach (string cap in new[] { "table.banding", "table.row_height",
                 "table.column_width" })
            Check(PowerPointFidelity.Classify(cap) ==
                  PowerPointFidelity.SnapshotNeed.TableState,
                "lane-ppt: classify table-state " + cap);
        foreach (string cap in new[] { "slide.layout_by_name",
                 "slide.follow_master_graphics", "slide.footer",
                 "slide.slide_number", "notes.direction" })
            Check(PowerPointFidelity.Classify(cap) ==
                  PowerPointFidelity.SnapshotNeed.SlideState,
                "lane-ppt: classify slide-state " + cap);
        foreach (string cap in new[] { "shape.group", "shape.ungroup",
                 "table.merge_cells", "table.split_cell", "section.rename",
                 "section.delete", "transition.apply_all",
                 "animation.set", "notes.append" })
            Check(PowerPointFidelity.Classify(cap) ==
                  PowerPointFidelity.SnapshotNeed.None,
                "lane-ppt: classify honest no-snapshot " + cap);

        // --- shape-state expectation + guard ---
        var shapeBefore = new JournalPptShapeState
        {
            Name = "Chart 1", AlternativeText = "old",
            TextDirection = 0, Alignment = 1,
            CropLeft = 0, CropRight = 0, CropTop = 0, CropBottom = 0,
            ChartTitle = "Old", ChartHasTitle = 1, ChartHasLegend = 0,
            ChartLegendPosition = 0, ChartType = 53, ChartDataLabels = 0,
            ShapeTitle = "", ShapeDecorative = 0
        };
        var altAfter = PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
            "shape.alt_text", Args("{\"altText\":\"  نمودار فروش  \"}"));
        Check(altAfter.AlternativeText == "نمودار فروش",
            "lane-ppt: alt-text expectation trimmed");
        Check(PowerPointFidelity.GuardMatchesShape(
                PowerPointFidelity.CloneShape(altAfter), shapeBefore,
                altAfter, PowerPointFidelity.ShapeChangedFields(
                    "shape.alt_text", Args("{}")), "shape.alt_text"),
            "lane-ppt: alt-text guard matches landed state");
        var altLive = PowerPointFidelity.CloneShape(altAfter);
        altLive.AlternativeText = "user edit";
        Check(!PowerPointFidelity.GuardMatchesShape(altLive, shapeBefore,
                altAfter, PowerPointFidelity.ShapeChangedFields(
                    "shape.alt_text", Args("{}")), "shape.alt_text"),
            "lane-ppt: alt-text guard refuses later user edit");
        var dirAfter = PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
            "text.direction", Args("{\"direction\":\"rtl\"}"));
        Check(dirAfter.TextDirection == 1 && dirAfter.Alignment == 3,
            "lane-ppt: rtl expectation is direction+right alignment");
        var autoAfter = PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
            "text.direction", Args("{\"direction\":\"auto\"}"));
        Check(autoAfter.TextDirection == -2 && autoAfter.Alignment == -2,
            "lane-ppt: auto direction expectation needs adapter stamp");
        Check(!PowerPointFidelity.GuardMatchesShape(
                PowerPointFidelity.CloneShape(dirAfter), shapeBefore,
                autoAfter, PowerPointFidelity.ShapeChangedFields(
                    "text.direction", Args("{}")), "text.direction"),
            "lane-ppt: unstamped auto expectation never satisfies guard");
        var cropAfter = PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
            "picture.crop", Args("{\"left\":12,\"top\":6}"));
        Check(cropAfter.CropLeft == 12 && cropAfter.CropTop == 6 &&
              cropAfter.CropRight == 0,
            "lane-ppt: crop expectation touches named edges only");
        var titleAfter = PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
            "chart.title", Args("{\"title\":\"\"}"));
        Check(titleAfter.ChartHasTitle == 0 && titleAfter.ChartTitle == "",
            "lane-ppt: empty chart title clears");
        var legendAfter = PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
            "chart.legend",
            Args("{\"visible\":true,\"position\":\"bottom\"}"));
        Check(legendAfter.ChartHasLegend == 1 &&
              legendAfter.ChartLegendPosition == -4107,
            "lane-ppt: legend expectation");
        Check(PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
                "chart.type", Args("{\"type\":\"pie\"}")).ChartType == 5,
            "lane-ppt: chart type expectation");
        Check(PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
                "chart.data_labels",
                Args("{\"visible\":true}")).ChartDataLabels == 1,
            "lane-ppt: data-labels expectation");
        // Hyperlink guard expects the trimmed stored URL.
        Check(PowerPointFidelity.ExpectedShapeAfter(shapeBefore,
                "hyperlink.add",
                Args("{\"url\":\"  https://example.com  \"}"))
                .HyperlinkAddress == "https://example.com",
            "lane-ppt: hyperlink expectation trimmed like apply");
        // Multi-line alt/chart-title guards use PowerPoint's \r
        // round-trip, not ordinal \n comparison.
        var altMulti = PowerPointFidelity.CloneShape(shapeBefore);
        altMulti.AlternativeText = "one\rtwo";
        var altExpected = PowerPointFidelity.CloneShape(shapeBefore);
        altExpected.AlternativeText = "one\ntwo";
        Check(PowerPointFidelity.ShapeFieldEquals(altMulti,
                altExpected, "AlternativeText"),
            "lane-ppt: alt-text guard accepts \\r round-trip");
        altMulti.ChartTitle = "one\rtwo";
        altExpected.ChartTitle = "one\ntwo";
        Check(PowerPointFidelity.ShapeFieldEquals(altMulti,
                altExpected, "ChartTitle"),
            "lane-ppt: chart-title guard accepts \\r round-trip");

        // --- slide-state expectation + guard ---
        var slideBefore = new JournalPptSlideState
        {
            LayoutName = "Title and Content", LayoutIndex = 2,
            FollowMasterGraphics = 1, FooterVisible = 0,
            FooterText = "", SlideNumberVisible = 0,
            NotesAlignment = 1, NotesTextDirection = 0
        };
        var layoutAfter = PowerPointFidelity.ExpectedSlideAfter(slideBefore,
            "slide.layout_by_name", Args("{\"name\":\"Section Header\"}"));
        Check(layoutAfter.LayoutName == "Section Header" &&
              layoutAfter.LayoutIndex == 0,
            "lane-ppt: layout-by-name expectation awaits index stamp");
        Check(!PowerPointFidelity.GuardMatchesSlide(
                PowerPointFidelity.CloneSlide(layoutAfter), layoutAfter,
                PowerPointFidelity.SlideChangedFields(
                    "slide.layout_by_name")),
            "lane-ppt: unstamped layout index never satisfies guard");
        layoutAfter.LayoutIndex = 5;
        Check(PowerPointFidelity.GuardMatchesSlide(
                PowerPointFidelity.CloneSlide(layoutAfter), layoutAfter,
                PowerPointFidelity.SlideChangedFields(
                    "slide.layout_by_name")),
            "lane-ppt: stamped layout guard matches");
        var footerAfter = PowerPointFidelity.ExpectedSlideAfter(slideBefore,
            "slide.footer",
            Args("{\"text\":\"مکتب نمونه\",\"visible\":true}"));
        Check(footerAfter.FooterText == "مکتب نمونه" &&
              footerAfter.FooterVisible == 1,
            "lane-ppt: footer expectation");
        Check(PowerPointFidelity.GuardMatchesSlide(
                PowerPointFidelity.CloneSlide(footerAfter), footerAfter,
                PowerPointFidelity.SlideChangedFields("slide.footer")),
            "lane-ppt: footer guard matches");
        var footerLive = PowerPointFidelity.CloneSlide(footerAfter);
        footerLive.FooterText = "changed";
        Check(!PowerPointFidelity.GuardMatchesSlide(footerLive, footerAfter,
                PowerPointFidelity.SlideChangedFields("slide.footer")),
            "lane-ppt: footer guard refuses later edit");
        var footerMulti = PowerPointFidelity.CloneSlide(footerAfter);
        footerMulti.FooterText = "one\rtwo";
        var footerExpected = PowerPointFidelity.CloneSlide(footerAfter);
        footerExpected.FooterText = "one\ntwo";
        Check(PowerPointFidelity.GuardMatchesSlide(footerMulti,
                footerExpected,
                PowerPointFidelity.SlideChangedFields("slide.footer")),
            "lane-ppt: footer guard accepts \\r round-trip");
        Check(PowerPointFidelity.ExpectedSlideAfter(slideBefore,
                "slide.follow_master_graphics",
                Args("{\"enabled\":false}")).FollowMasterGraphics == 0,
            "lane-ppt: master-graphics expectation");
        Check(PowerPointFidelity.ExpectedSlideAfter(slideBefore,
                "slide.slide_number",
                Args("{\"visible\":true}")).SlideNumberVisible == 1,
            "lane-ppt: slide-number expectation");
        var notesDirAfter = PowerPointFidelity.ExpectedSlideAfter(slideBefore,
            "notes.direction", Args("{\"direction\":\"rtl\"}"));
        Check(notesDirAfter.NotesTextDirection == 1 &&
              notesDirAfter.NotesAlignment == 3,
            "lane-ppt: notes rtl expectation");

        // --- table-state expectation + guard ---
        var tableBefore = new JournalPptTableState
        {
            Rows = 2, Columns = 2,
            CellTexts = new List<string> { "a", "b", "c", "d" },
            RowHeights = new List<double> { 20, 20 },
            ColumnWidths = new List<double> { 100, 100 },
            HorzBanding = 1, VertBanding = 0, FirstRow = 1,
            LastRow = 0, FirstColumn = 0, LastColumn = 0
        };
        var bandingAfter = PowerPointFidelity.ExpectedTableAfter(tableBefore,
            "table.banding",
            Args("{\"horizontal\":false,\"firstColumn\":true}"));
        Check(bandingAfter.HorzBanding == 0 &&
              bandingAfter.FirstColumn == 1 &&
              bandingAfter.FirstRow == 1 && bandingAfter.Rows == 2,
            "lane-ppt: banding expectation keeps other flags/dimensions");
        Check(PowerPointFidelity.GuardMatchesTable(
                PowerPointFidelity.CloneTable(bandingAfter), bandingAfter),
            "lane-ppt: banding guard matches");
        var bandingLive = PowerPointFidelity.CloneTable(bandingAfter);
        bandingLive.FirstRow = 0;
        Check(!PowerPointFidelity.GuardMatchesTable(bandingLive,
                bandingAfter),
            "lane-ppt: banding guard refuses later flag edit");
        var heightAfter = PowerPointFidelity.ExpectedTableAfter(tableBefore,
            "table.row_height", Args("{\"row\":2,\"height\":36}"));
        Check(heightAfter.RowHeights[1] == 36 &&
              heightAfter.RowHeights[0] == 20,
            "lane-ppt: row-height expectation");
        var heightLive = PowerPointFidelity.CloneTable(heightAfter);
        heightLive.RowHeights[1] = 50;
        // Auto-grow: PowerPoint may grow a row past the requested
        // height to fit text; that is not a later user edit.
        Check(PowerPointFidelity.GuardMatchesTable(heightLive, heightAfter),
            "lane-ppt: row-height guard allows auto-grow");
        heightLive.RowHeights[1] = 20;
        Check(!PowerPointFidelity.GuardMatchesTable(heightLive, heightAfter),
            "lane-ppt: row-height guard refuses later shrink");
        var widthAfter = PowerPointFidelity.ExpectedTableAfter(tableBefore,
            "table.column_width", Args("{\"column\":1,\"width\":140}"));
        Check(widthAfter.ColumnWidths[0] == 140,
            "lane-ppt: column-width expectation");
        Check(PowerPointFidelity.ExpectedTableAfter(tableBefore,
                "table.row_height", Args("{\"row\":9,\"height\":36}")) == null,
            "lane-ppt: row-height out of range has no expectation");

        // --- source contracts: registry, preview, journal wiring ---
        string root = RepoRoot();
        Check(root != null, "lane-ppt: repo root located");
        if (root == null) return;
        string expansion = Read(root,
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        string extensions = Read(root,
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string engine = Read(root,
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string adapter = Read(root,
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        string csproj = Read(root, "src/OMNIX.Core/OMNIX.Core.csproj");
        string[] newCaps =
        {
            "slide.layout_by_name", "slide.follow_master_graphics",
            "slide.footer", "slide.slide_number", "section.rename",
            "section.delete", "shape.group", "shape.ungroup",
            "shape.alt_text", "picture.crop", "text.direction",
            "table.merge_cells", "table.split_cell", "table.banding",
            "table.row_height", "table.column_width", "chart.title",
            "chart.legend", "chart.type", "chart.data_labels",
            "notes.append", "notes.direction", "transition.apply_all",
            "animation.set"
        };
        foreach (string cap in newCaps)
        {
            Check(expansion.Contains("Add(x, \"" + cap + "\""),
                "lane-ppt: descriptor registered " + cap);
            Check(expansion.Contains("case \"" + cap + "\""),
                "lane-ppt: preview/apply case present " + cap);
        }
        Check(extensions.Contains(
                "x.AddRange(OfficeCapabilityPowerPoint.Descriptors())"),
            "lane-ppt: descriptors wired into registry");
        Check(extensions.Contains(
                "OfficeCapabilityPowerPoint.TryApplyPowerPoint(app,id,a)"),
            "lane-ppt: apply dispatch wired");
        Check(engine.Contains(
                "OfficeCapabilityPowerPoint.DescribePreview(p,id"),
            "lane-ppt: preview validation wired before confirmation");
        Check(engine.Contains("ValidateAutoShapeType"),
            "lane-ppt: shape.add uses expanded autoshape whitelist");
        Check(csproj.Contains("OfficeCapabilityPowerPoint.cs"),
            "lane-ppt: new file in Core project");
        Check(adapter.Contains("capability == \"notes.append\""),
            "lane-ppt: notes.append journal snapshot wired");
        Check(adapter.Contains("slide.layout_by_name") &&
              adapter.Contains("notes.direction") &&
              adapter.Contains("text.direction"),
            "lane-ppt: journal stamps for layout/direction wired");
        Check(expansion.Contains("read-back verification failed"),
            "lane-ppt: apply read-back verification present");
        Check(expansion.Contains("EVERY") &&
              expansion.Contains("همه اسلایدها"),
            "lane-ppt: apply-to-all preview warns in English and Persian");
        // Bug-hunt regressions (COM side pinned by source contract;
        // real PowerPoint remains unproven).
        Check(expansion.Contains("mergedWidth / columns") &&
              expansion.Contains("mergedHeight / rows") &&
              !expansion.Contains("afterRows == 1"),
            "lane-ppt: split read-back is subcell geometry, not 1x1 span");
        Check(expansion.Contains("SlideShowTransition.Duration") &&
              expansion.Contains("seconds.Value, 0.05"),
            "lane-ppt: transition apply-all verifies duration");
        Check(expansion.Contains("private static string TextArg") &&
              expansion.Contains("ValidatePlainText"),
            "lane-ppt: strict string + plain-text args in preview");
        Check(adapter.Contains("_pendingNewSlideArgs") &&
              adapter.Contains("_pendingCreatedShapeArgs") &&
              adapter.Contains("Capture and clear the pending snapshots"),
            "lane-ppt: pending snapshots args-bound and cleared");
        Check(adapter.Contains("_pendingNotesSlideId") &&
              adapter.Contains("target slide changed after the preview"),
            "lane-ppt: speaker-notes identity guard wired");
        Check(adapter.Contains("ValidateRestoreShapeFields") &&
              adapter.Contains("ValidateRestoreSlideFields") &&
              adapter.Contains("Journal revert read-back verification failed"),
            "lane-ppt: revert pre-validation + read-back wired");
        Check(adapter.Contains("ValidateCapabilityPreviewTarget"),
            "lane-ppt: live slide/notes-cap preview check wired");
        // Safety boundary: no new escape hatches.
        foreach (string forbidden in new[] { "ExecuteMso", "Run(",
                 "Shell", "VBA", "AddMediaObject", "ExportAsFixedFormat",
                 "SaveAs" })
            Check(!expansion.Contains(forbidden),
                "lane-ppt: no escape hatch " + forbidden);
    }
}
