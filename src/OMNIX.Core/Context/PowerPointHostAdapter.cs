using System;
using System.Collections.Generic;
using System.Text;
using Ppt = Microsoft.Office.Interop.PowerPoint;
using Office = Microsoft.Office.Core;
using OMNIX.Core.Errors;
using OMNIX.Core.Tools;
using OMNIX.Core.Util;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// PowerPoint adapter (spec Section 3, Layer 3): Presentation, current slide as image for
    /// Vision, speaker notes, shapes/text. Write tools: insert_slide, add_speaker_notes.
    /// </summary>
    public sealed class PowerPointHostAdapter : IHostAdapter, IChangeReverter, IRequestScopeIdentityHost, IIndexedHostAdapter, IVisibleOfficeExecutionHost, IOfficeCapabilityHost, IOfficeAccessHost, Agent.IPlanVerificationHost, IStructuralLayoutHost
    {
        private const int MaxSlideTitleChars = 500;
        private const int MaxSlideBodyChars = 20000;
        private const int MaxSpeakerNotesChars = 20000;
        private const int PreviewChars = 4000;

        private readonly Ppt.Application _app;
        private readonly Func<int> _maxChars;
        private Office.IRibbonUI _ribbonUi;

        public PowerPointHostAdapter(Ppt.Application app, Func<int> maxChars)
        {
            _app = app;
            _maxChars = maxChars;
        }

        public HostType Host { get { return HostType.PowerPoint; } }
        public string HostDisplayName { get { return "PowerPoint"; } }

        public string CheckPostcondition(Newtonsoft.Json.Linq.JObject check) { return Agent.OfficePostconditions.PowerPointCheck(_app, check); }

        public string ReadOfficeAccess()
        {
            try
            {
                if (_app.Presentations.Count == 0) return "host=PowerPoint; documentPresent=false; reason=No active presentation.";
                var presentation = CapabilityArgs.ActivePresentation(_app);
                return "host=PowerPoint; documentPresent=true; writeToolsExposed=true; readOnly=" + presentation.ReadOnly +
                    "; nativeOfficeValidationStillRequired=true; approvalRequired=true";
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("gateway", "Office access inspection failed", ex);
                return "accessInspection=unknown; reason=Office did not return its state; do not infer that all write tools are unavailable";
            }
        }

        public string CapabilitySummary
        {
            get
            {
                return "PowerPoint direct object-model access: presentation/slide map, shape text, tables, grouped objects, speaker notes, slide/current-view capture, confirmed slide insertion and speaker-note updates. OMNIX visibly navigates to the real slide/shape and activates the relevant native Ribbon tab when possible.";
            }
        }

        public void BindRibbon(Office.IRibbonUI ribbonUi) { _ribbonUi = ribbonUi; }

        public void RevealOperation(string toolName, ToolArguments args, OfficeExecutionStage stage)
        {
            if (toolName == ToolNames.ExecuteOfficeCapability)
            {
                try
                {
                    string capability = args.Get("capability", "");
                    var nested = args.Token("args") as Newtonsoft.Json.Linq.JObject;
                    int slideIndex = 0;
                    if (nested != null && nested["slide"] != null) int.TryParse(nested["slide"].ToString(), out slideIndex);
                    ActivateCapabilityRibbonTab(capability);
                    if (slideIndex > 0 && _app.ActiveWindow != null && CapabilityArgs.ActivePresentation(_app) != null &&
                        slideIndex <= CapabilityArgs.ActivePresentation(_app).Slides.Count)
                        _app.ActiveWindow.View.GotoSlide(slideIndex);
                }
                catch { }
            }
            ActivateRelevantRibbonTab(toolName);
            try
            {
                var pres = CapabilityArgs.ActivePresentation(_app);
                var win = _app.ActiveWindow;
                if (pres == null || win == null) return;

                int slideIndex = 0;
                if (toolName == ToolNames.ReadDocumentSection || toolName == ToolNames.CaptureSlideAsImage ||
                    toolName == ToolNames.AddSpeakerNotes)
                    int.TryParse(args.Get("slide", "0"), out slideIndex);
                else if (toolName == ToolNames.InsertSlide && stage == OfficeExecutionStage.Verify)
                    int.TryParse(args.Get("index", "0"), out slideIndex);

                if (slideIndex <= 0)
                {
                    var active = ResolveActiveSlide();
                    if (active != null) slideIndex = active.SlideIndex;
                }
                if (slideIndex <= 0 || slideIndex > pres.Slides.Count) return;

                try { win.View.GotoSlide(slideIndex); } catch { }
                var slide = pres.Slides[slideIndex];

                if (toolName == ToolNames.ReadDocumentSection)
                {
                    int shapeIndex = 0;
                    int.TryParse(args.Get("shape", "0"), out shapeIndex);
                    if (shapeIndex >= 1 && shapeIndex <= slide.Shapes.Count)
                    {
                        try { slide.Shapes[shapeIndex].Select(Office.MsoTriState.msoFalse); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("ui", "PowerPoint visible execution target reveal failed", ex);
            }
        }

        private void ActivateCapabilityRibbonTab(string capability)
        {
            if (_ribbonUi == null || string.IsNullOrWhiteSpace(capability)) return;
            string tab = capability.StartsWith("animation.", StringComparison.OrdinalIgnoreCase)
                ? "TabAnimations"
                : capability.StartsWith("transition.", StringComparison.OrdinalIgnoreCase)
                    ? "TabTransitions"
                    : capability.StartsWith("slide.background", StringComparison.OrdinalIgnoreCase)
                        ? "TabDesign"
                        : capability.StartsWith("shape.", StringComparison.OrdinalIgnoreCase) ||
                          capability.StartsWith("table.", StringComparison.OrdinalIgnoreCase) ||
                          capability.StartsWith("hyperlink.", StringComparison.OrdinalIgnoreCase)
                            ? "TabInsert"
                            : "TabHome";
            try { _ribbonUi.ActivateTabMso(tab); } catch { }
        }

        private void ActivateRelevantRibbonTab(string toolName)
        {
            string tab = null;
            switch (toolName)
            {
                case ToolNames.InsertSlide: tab = "TabHome"; break;
                case ToolNames.AddSpeakerNotes: tab = "TabView"; break;
                case ToolNames.ReadDocumentMap:
                case ToolNames.ReadDocumentSection:
                case ToolNames.CaptureSlideAsImage:
                case ToolNames.CaptureCurrentViewAsImage: tab = "TabView"; break;
            }
            if (tab == null || _ribbonUi == null) return;
            try { _ribbonUi.ActivateTabMso(tab); }
            catch { }
        }

        public OfficeContext ReadScopeIdentity()
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) throw new InvalidOperationException("No active Office document.");
            return new OfficeContext { Host = HostType.PowerPoint, DocumentName = pres.Name, DocumentPath = pres.FullName };
        }

        public OfficeContext ReadContext()
        {
            var ctx = new OfficeContext { Host = HostType.PowerPoint };
            try
            {
                var pres = CapabilityArgs.ActivePresentation(_app);
                if (pres == null) return ctx;
                ctx.DocumentName = pres.Name;
                ctx.DocumentPath = pres.FullName;
                ctx.SlideCount = pres.Slides.Count;

                Ppt.Slide slide = ResolveActiveSlide();
                if (slide != null)
                {
                    ctx.CurrentSlideIndex = slide.SlideIndex;
                    ctx.SlideTitle = GetSlideTitle(slide);
                    ctx.NotesPreview = GetNotes(slide, Math.Min(1000, Math.Max(1, _maxChars())));
                    ctx.SelectionAddress = "Slide " + slide.SlideIndex;
                }
                else
                {
                    ctx.CurrentSlideIndex = 0;
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "PowerPointHostAdapter.ReadContext failed", ex);
            }
            return ctx;
        }

        public string ReadSelection()
        {
            try
            {
                var pres = CapabilityArgs.ActivePresentation(_app);
                if (pres == null) return "(no presentation open)";
                Ppt.Slide slide = ResolveActiveSlide();
                if (slide == null) return "(no active slide)";

                int cap = Math.Max(1, _maxChars());
                var sb = new StringBuilder();
                sb.AppendLine("Slide " + slide.SlideIndex + " of " + pres.Slides.Count);
                sb.AppendLine("Title: " + GetSlideTitle(slide));
                sb.AppendLine("Shapes text:");
                AppendShapesText(slide, sb, Math.Max(1, cap - sb.Length - 256));
                if (sb.Length < cap)
                {
                    int remaining = Math.Max(1, cap - sb.Length - 32);
                    sb.AppendLine("Speaker notes: " + GetNotes(slide, remaining));
                }
                return TextUtil.Truncate(sb.ToString(), cap);
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "PowerPointHostAdapter.ReadSelection failed", ex);
                return "(unable to read slide)";
            }
        }

        public string ReadDocument(int maxChars)
        {
            try
            {
                var pres = CapabilityArgs.ActivePresentation(_app);
                if (pres == null) return "(no presentation open)";

                int cap = Math.Max(1, Math.Min(maxChars, _maxChars()));
                var sb = new StringBuilder();
                sb.AppendLine("Presentation: " + pres.Name + " (" + pres.Slides.Count + " slides)");
                for (int i = 1; i <= pres.Slides.Count && sb.Length < cap; i++)
                {
                    var slide = pres.Slides[i];
                    sb.AppendLine();
                    sb.AppendLine("--- Slide " + i + " ---");
                    sb.AppendLine("Title: " + GetSlideTitle(slide));
                    int remaining = Math.Max(1, cap - sb.Length);
                    AppendShapesText(slide, sb, remaining);
                }
                return TextUtil.Truncate(sb.ToString(), cap);
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "PowerPointHostAdapter.ReadDocument failed", ex);
                return "(unable to read presentation)";
            }
        }

        public string ReadDocumentMap(int offset)
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) throw new InvalidOperationException("No PowerPoint presentation is open.");
            offset = Math.Max(0, offset);
            int total = pres.Slides.Count, end = Math.Min(total, offset + 20);
            var sb = new StringBuilder();
            sb.AppendLine("Slides=" + total + "; offset=" + offset);
            for (int i = offset + 1; i <= end; i++)
            {
                var slide = pres.Slides[i];
                int textShapes = 0, tables = 0, groups = 0, pictures = 0, charts = 0;
                foreach (Ppt.Shape shape in slide.Shapes)
                {
                    try
                    {
                        if (shape.HasTextFrame == Office.MsoTriState.msoTrue &&
                            shape.TextFrame.HasText == Office.MsoTriState.msoTrue) textShapes++;
                        if (shape.HasTable == Office.MsoTriState.msoTrue) tables++;
                        if (shape.Type == Office.MsoShapeType.msoGroup) groups++;
                        if (shape.Type == Office.MsoShapeType.msoPicture ||
                            shape.Type == Office.MsoShapeType.msoLinkedPicture) pictures++;
                        if (shape.Type == Office.MsoShapeType.msoChart) charts++;
                    }
                    catch { }
                }
                string notes = GetNotes(slide, 220);
                sb.AppendLine("slide=" + i + "; shapes=" + slide.Shapes.Count
                    + "; textShapes=" + textShapes + "; tables=" + tables + "; groups=" + groups
                    + "; pictures=" + pictures + "; charts=" + charts
                    + "; notes=" + (string.IsNullOrWhiteSpace(notes) ? "no" : "yes")
                    + "; title=" + TextUtil.Truncate(GetSlideTitle(slide), 120));
            }
            sb.AppendLine("nextOffset=" + (end < total ? end.ToString() : "none"));
            sb.AppendLine("Use read_document_section by slide/shape for text, tables, groups and object metadata, or {slide,part:'notes',start,count} for speaker notes. This is direct PowerPoint object-model inspection.");
            return sb.ToString();
        }

        public string ReadDocumentSection(ToolArguments args)
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) throw new InvalidOperationException("No PowerPoint presentation is open.");
            int slideIndex = args.Integer("slide", 1, 1, pres.Slides.Count);
            var slide = pres.Slides[slideIndex];
            string part = (args.Get("part", "") ?? "").Trim().ToLowerInvariant();

            if (part == "notes")
            {
                var noteShape = GetNotesBodyShape(slide);
                if (noteShape == null || noteShape.TextFrame == null) return "This slide has no readable notes body.";
                var noteRange = noteShape.TextFrame.TextRange;
                int noteStart = args.Integer("start", 0, 0, noteRange.Length);
                int noteCount = args.Integer("count", 3000, 1, 4000);
                int noteLength = Math.Min(noteCount, noteRange.Length - noteStart);
                string noteText = noteLength == 0 ? "" : noteRange.Characters(noteStart + 1, noteLength).Text;
                return "Slide=" + slideIndex + "; part=notes; text [" + noteStart + "," + (noteStart + noteLength)
                    + "); nextStart=" + (noteStart + noteLength < noteRange.Length ? (noteStart + noteLength).ToString() : "none")
                    + "\n" + noteText;
            }

            if (slide.Shapes.Count == 0) return "Slide=" + slideIndex + " has no shapes.";
            int shapeIndex = args.Integer("shape", 1, 1, slide.Shapes.Count);
            var shape = slide.Shapes[shapeIndex];

            try
            {
                if (shape.HasTable == Office.MsoTriState.msoTrue)
                {
                    var table = shape.Table;
                    var sb = new StringBuilder();
                    sb.AppendLine("Slide=" + slideIndex + "; shape=" + shapeIndex + "; name=" + shape.Name
                        + "; type=table; rows=" + table.Rows.Count + "; columns=" + table.Columns.Count);
                    int emitted = 0;
                    for (int r = 1; r <= table.Rows.Count && emitted < 120; r++)
                    {
                        for (int col = 1; col <= table.Columns.Count && emitted < 120; col++)
                        {
                            string text = "";
                            try { text = table.Cell(r, col).Shape.TextFrame.TextRange.Text ?? ""; } catch { }
                            sb.AppendLine("row=" + r + ",column=" + col + "; text="
                                + Newtonsoft.Json.JsonConvert.SerializeObject(TextUtil.Truncate(text, 400)));
                            emitted++;
                        }
                    }
                    if (emitted < table.Rows.Count * table.Columns.Count)
                        sb.AppendLine("PARTIAL: table cell output capped at 120 cells.");
                    return sb.ToString();
                }
            }
            catch { }

            if (shape.Type == Office.MsoShapeType.msoGroup)
            {
                var sb = new StringBuilder();
                sb.AppendLine("Slide=" + slideIndex + "; shape=" + shapeIndex + "; name=" + shape.Name
                    + "; type=group; items=" + shape.GroupItems.Count);
                for (int i = 1; i <= shape.GroupItems.Count && i <= 80; i++)
                {
                    var item = shape.GroupItems[i];
                    string text = "";
                    try
                    {
                        if (item.HasTextFrame == Office.MsoTriState.msoTrue &&
                            item.TextFrame.HasText == Office.MsoTriState.msoTrue)
                            text = item.TextFrame.TextRange.Text ?? "";
                    }
                    catch { }
                    sb.AppendLine("item=" + i + "; name=" + item.Name + "; type=" + item.Type
                        + "; text=" + Newtonsoft.Json.JsonConvert.SerializeObject(TextUtil.Truncate(text, 300)));
                }
                return sb.ToString();
            }

            if (shape.HasTextFrame == Office.MsoTriState.msoTrue)
            {
                var range = shape.TextFrame.TextRange;
                int start = args.Integer("start", 0, 0, range.Length);
                int count = args.Integer("count", 3000, 1, 4000);
                int length = Math.Min(count, range.Length - start);
                string text = length == 0 ? "" : range.Characters(start + 1, length).Text;
                return "Slide=" + slideIndex + "; shape=" + shapeIndex + "; name=" + shape.Name
                    + "; type=" + shape.Type + "; text [" + start + "," + (start + length)
                    + "); nextStart=" + (start + length < range.Length ? (start + length).ToString() : "none")
                    + "\n" + text;
            }

            return "Slide=" + slideIndex + "; shape=" + shapeIndex + "; name=" + shape.Name
                + "; type=" + shape.Type + "; left=" + shape.Left + "; top=" + shape.Top
                + "; width=" + shape.Width + "; height=" + shape.Height
                + ". No text frame is present; visual pixels still require slide capture.";
        }

        public byte[] CaptureChartAsImage(string chartName) { return null; }

        public byte[] CaptureSlideAsImage(int slideIndexOneBased)
        {
            try
            {
                var pres = CapabilityArgs.ActivePresentation(_app);
                if (pres == null) return null;

                Ppt.Slide slide = null;
                if (slideIndexOneBased >= 1 && slideIndexOneBased <= pres.Slides.Count)
                    slide = pres.Slides[slideIndexOneBased];
                else if (slideIndexOneBased > pres.Slides.Count)
                    return null; // explicit index out of range: never substitute another slide
                if (slide == null) slide = ResolveActiveSlide();
                if (slide == null) return null;

                return TempImageCapture.FromExporter(path => slide.Export(path, "PNG", 1280, 720));
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "PowerPointHostAdapter.CaptureSlideAsImage failed", ex);
                return null;
            }
        }

        public byte[] CaptureCurrentViewAsImage()
        {
            return CaptureSlideAsImage(0);
        }

        /// <summary>Real PowerPoint layout metrics for the structural
        /// check: slide size, shape bounds, text length, rendered-text
        /// overflow (BoundHeight vs frame height) and smallest font.
        /// Bounded (60 shapes); only lengths/counts leave the adapter.</summary>
        public VisualLoop.StructuralLayout ReadStructuralLayout()
        {
            var layout = new VisualLoop.StructuralLayout();
            try
            {
                var pres = CapabilityArgs.ActivePresentation(_app);
                if (pres == null) return layout;
                try
                {
                    layout.SlideWidthPt = pres.PageSetup.SlideWidth;
                    layout.SlideHeightPt = pres.PageSetup.SlideHeight;
                }
                catch { }
                var slide = ResolveActiveSlide();
                if (slide == null) return layout;

                int shapes = 0;
                foreach (Ppt.Shape shape in slide.Shapes)
                {
                    if (shapes >= 60) break;
                    shapes++;
                    try
                    {
                        var item = new VisualLoop.LayoutShape
                        {
                            Left = shape.Left,
                            Top = shape.Top,
                            Width = shape.Width,
                            Height = shape.Height
                        };
                        if (shape.HasTextFrame == Office.MsoTriState.msoTrue &&
                            shape.TextFrame.HasText == Office.MsoTriState.msoTrue)
                        {
                            var range = shape.TextFrame.TextRange;
                            try { item.TextChars = range.Length; } catch { }
                            try
                            {
                                if (shape.Height > 0 && range.BoundHeight > 0)
                                    item.TextOverflowRatio =
                                        range.BoundHeight / (double)shape.Height;
                            }
                            catch { }
                            try
                            {
                                double size = range.Font.Size;
                                if (size > 0) item.MinFontSizePt = size;
                            }
                            catch { }
                            if (item.TextChars > layout.LongestLineChars)
                                layout.LongestLineChars = item.TextChars;
                            int titleId = -1;
                            try { if (slide.Shapes.Title != null) titleId = slide.Shapes.Title.Id; } catch { }
                            if (item.TextChars > layout.TitleChars && shape.Id == titleId)
                                layout.TitleChars = item.TextChars;
                        }
                        if (shape.HasTable == Office.MsoTriState.msoTrue)
                        {
                            layout.TableCount++;
                            var table = shape.Table;
                            for (int c = 1; c <= Math.Min(table.Columns.Count, 12); c++)
                            {
                                var column = new VisualLoop.LayoutColumn
                                {
                                    WidthChars = table.Columns[c].Width / 7.0,
                                    WrapText = true
                                };
                                for (int r = 1; r <= Math.Min(table.Rows.Count, 20); r++)
                                {
                                    try
                                    {
                                        int chars = table.Cell(r, c).Shape
                                            .TextFrame.TextRange.Length;
                                        int lines = column.WidthChars > 0
                                            ? (int)Math.Ceiling(chars / column.WidthChars) : 0;
                                        if (lines > 12 &&
                                            chars > column.LongestContentChars)
                                            column.LongestContentChars = chars;
                                    }
                                    catch { }
                                }
                                if (column.LongestContentChars > 0)
                                    column.WrapText = false;
                                layout.TableColumns.Add(column);
                            }
                        }
                        layout.Shapes.Add(item);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug",
                    "PowerPointHostAdapter.ReadStructuralLayout failed", ex);
            }
            return layout;
        }

        public string ListCapabilities(string query, int offset) { return OfficeCapabilityRegistry.Search(HostType.PowerPoint, query, offset); }
        public WritePreview PrepareCapability(string argumentsJson)
        {
            var preview = PowerPointCapabilityEngine.Prepare(_app, argumentsJson);
            try
            {
                var derived = WriteTargeting.Derive("PowerPoint", ToolNames.ExecuteOfficeCapability, argumentsJson);
                if (derived.Citations.Count > 0) preview.Citations = derived.Citations;
                preview.TargetLabel = derived.Label;
                // Before-text snapshots for the text-setting capabilities.
                var root = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}");
                string capability = (string)root["capability"];
                var args = root["args"] as Newtonsoft.Json.Linq.JObject ?? root;
                int slideIndex = 0;
                int.TryParse(Convert.ToString(args["slide"]), out slideIndex);
                var slide = slideIndex > 0 ? GetSlide(slideIndex) : ResolveActiveSlide();
                if (slide != null && capability == "notes.set")
                {
                    preview.JournalSnapshot = new JournalSnapshot
                    {
                        Kind = JournalRevertKind.PowerPointNotesText,
                        SlideIndex = slide.SlideIndex,
                        BeforeText = GetNotes(slide, MaxSpeakerNotesChars)
                    };
                }
                else if (slide != null && (capability == "shape.text" || capability == "table.cell_text"))
                {
                    string shapeName = Convert.ToString(args["shape"]);
                    Ppt.Shape shape = null;
                    int shapeIndex;
                    try
                    {
                        shape = int.TryParse(shapeName, out shapeIndex)
                            ? slide.Shapes[shapeIndex] : slide.Shapes[shapeName];
                    }
                    catch { }
                    if (shape != null)
                    {
                        int row = 0, column = 0;
                        int.TryParse(Convert.ToString(args["row"]), out row);
                        int.TryParse(Convert.ToString(args["column"]), out column);
                        string beforeText = null;
                        try
                        {
                            beforeText = capability == "table.cell_text" && row > 0 && column > 0
                                ? shape.Table.Cell(row, column).Shape.TextFrame.TextRange.Text
                                : shape.TextFrame.TextRange.Text;
                        }
                        catch { }
                        if (beforeText != null)
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.PowerPointShapeText,
                                SlideIndex = slide.SlideIndex,
                                ShapeName = shape.Name,
                                TableRow = capability == "table.cell_text" ? row : 0,
                                TableColumn = capability == "table.cell_text" ? column : 0,
                                BeforeText = beforeText,
                                Truncated = beforeText.Length > 20000
                            };
                    }
                }
            }
            catch { /* targeting/snapshot is best-effort; preview still valid */ }
            return preview;
        }

        /// <summary>Undo journal revert for PowerPoint: restore notes/shape
        /// text, or delete the inserted slide (matched by its exact title;
        /// ambiguous matches fail honestly).</summary>
        public bool TryRevertChange(JournalEntry entry, out string error)
        {
            error = null;
            var snapshot = entry != null ? entry.Snapshot : null;
            if (snapshot == null || snapshot.Truncated ||
                snapshot.Kind == JournalRevertKind.None)
            {
                error = "No before-snapshot exists for this change.";
                return false;
            }
            try
            {
                var pres = CapabilityArgs.ActivePresentation(_app);
                if (pres == null) { error = "No presentation open."; return false; }
                try { _app.StartNewUndoEntry(); } catch { }
                switch (snapshot.Kind)
                {
                    case JournalRevertKind.PowerPointNotesText:
                    {
                        var slide = GetSlide(snapshot.SlideIndex);
                        var shape = slide != null ? GetNotesBodyShape(slide) : null;
                        if (shape == null || shape.TextFrame == null)
                        {
                            error = "Speaker-notes placeholder is unavailable on slide " + snapshot.SlideIndex + ".";
                            return false;
                        }
                        shape.TextFrame.TextRange.Text = snapshot.BeforeText ?? "";
                        return true;
                    }
                    case JournalRevertKind.PowerPointShapeText:
                    {
                        var slide = GetSlide(snapshot.SlideIndex);
                        Ppt.Shape shape = null;
                        try { shape = slide != null ? slide.Shapes[snapshot.ShapeName] : null; } catch { }
                        if (shape == null)
                        {
                            error = "Shape \"" + snapshot.ShapeName + "\" no longer exists on slide " + snapshot.SlideIndex + ".";
                            return false;
                        }
                        if (snapshot.TableRow > 0 && snapshot.TableColumn > 0)
                            shape.Table.Cell(snapshot.TableRow, snapshot.TableColumn)
                                .Shape.TextFrame.TextRange.Text = snapshot.BeforeText ?? "";
                        else
                            shape.TextFrame.TextRange.Text = snapshot.BeforeText ?? "";
                        return true;
                    }
                    case JournalRevertKind.PowerPointNewSlide:
                    {
                        Ppt.Slide match = null;
                        int matches = 0;
                        foreach (Ppt.Slide slide in pres.Slides)
                        {
                            if (string.Equals(GetSlideTitle(slide), snapshot.AfterText,
                                    StringComparison.Ordinal))
                            {
                                match = slide;
                                matches++;
                            }
                        }
                        if (matches != 1)
                        {
                            error = matches == 0
                                ? "The inserted slide (title \"" + snapshot.AfterText + "\") was not found."
                                : "Several slides share that title; delete the inserted one manually.";
                            return false;
                        }
                        match.Delete();
                        return true;
                    }
                    default:
                        error = "This change cannot be reverted from PowerPoint.";
                        return false;
                }
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
        public void ApplyCapability(string argumentsJson)
        {
            try { _app.StartNewUndoEntry(); } catch { }
            PowerPointCapabilityEngine.Apply(_app, argumentsJson);
        }

        public WritePreview PrepareWrite(string toolName, string argumentsJson)
        {
            if (toolName == ToolNames.ExecuteOfficeCapability) return PrepareCapability(argumentsJson);
            var args = ToolArguments.Parse(argumentsJson);
            switch (toolName)
            {
                case ToolNames.InsertSlide:
                {
                    string title = RequireBounded(args.Get("title", "") ?? "", MaxSlideTitleChars, "slide title", toolName);
                    string body = RequireBounded(args.Get("body", "") ?? "", MaxSlideBodyChars, "slide body", toolName);
                    int requested = ParseInt(args.Get("index", "0"), 0);
                    int resolved = NormalizeInsertIndex(requested);
                    return new WritePreview
                    {
                        ToolName = toolName,
                        Title = "PowerPoint — insert slide",
                        Before = "Presentation currently has " + ActiveSlideCount() + " slides.",
                        After = "A new slide will be added at position " + resolved +
                                " with title: " + TextUtil.Truncate(string.IsNullOrEmpty(title) ? "(empty)" : title, 500) +
                                (string.IsNullOrEmpty(body) ? "" : Environment.NewLine +
                                 "Body characters: " + body.Length + Environment.NewLine + TextUtil.Truncate(body, PreviewChars)),
                        ArgumentsJson = argumentsJson,
                        TargetLabel = "Slide " + resolved,
                        Citations = new List<Agent.Database.CellCitation>
                        {
                            new Agent.Database.CellCitation
                            {
                                Sheet = "Slide " + resolved, Address = null,
                                Label = toolName,
                                Kind = Agent.Database.CitationKind.GeneralTarget
                            }
                        },
                        JournalSnapshot = string.IsNullOrWhiteSpace(title) ? null : new JournalSnapshot
                        {
                            Kind = JournalRevertKind.PowerPointNewSlide,
                            SlideIndex = resolved,
                            AfterText = title
                        }
                    };
                }
                case ToolNames.AddSpeakerNotes:
                {
                    int idx = ParseInt(args.Get("slide", "0"), 0);
                    Ppt.Slide slide = GetSlide(idx);
                    if (slide == null)
                        throw new OmnixException(ErrorCode.CORE_ERROR, "Cannot resolve target slide.", toolName, "Open or select the target slide.");
                    string notes = RequireBounded(args.Get("notes", "") ?? "", MaxSpeakerNotesChars, "speaker notes", toolName);
                    string before = GetNotes(slide, PreviewChars);
                    return new WritePreview
                    {
                        ToolName = toolName,
                        Title = "PowerPoint — add speaker notes",
                        Before = "Current notes of slide " + slide.SlideIndex + ": " + TextUtil.Truncate(before, PreviewChars),
                        After = "New notes characters: " + notes.Length + Environment.NewLine + TextUtil.Truncate(notes, PreviewChars) +
                                (notes.Length > PreviewChars ? Environment.NewLine + "…[notes preview truncated]" : ""),
                        ArgumentsJson = argumentsJson,
                        TargetLabel = "Slide " + slide.SlideIndex + " notes",
                        Citations = new List<Agent.Database.CellCitation>
                        {
                            new Agent.Database.CellCitation
                            {
                                Sheet = "Slide " + slide.SlideIndex + " notes", Address = null,
                                Label = toolName,
                                Kind = Agent.Database.CitationKind.GeneralTarget
                            }
                        },
                        JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.PowerPointNotesText,
                            SlideIndex = slide.SlideIndex,
                            BeforeText = GetNotes(slide, MaxSpeakerNotesChars)
                        }
                    };
                }
                default:
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "Tool '" + toolName + "' is not supported by PowerPoint.",
                        "PowerPointHostAdapter.PrepareWrite", "Use insert_slide or add_speaker_notes.");
            }
        }

        public void ApplyWrite(string toolName, string argumentsJson)
        {
            if (toolName == ToolNames.ExecuteOfficeCapability) { ApplyCapability(argumentsJson); return; }
            var args = ToolArguments.Parse(argumentsJson);
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null)
                throw new OmnixException(ErrorCode.CORE_ERROR, "No presentation open.", toolName, "Open a presentation.");

            try { _app.StartNewUndoEntry(); } catch { }

            switch (toolName)
            {
                case ToolNames.InsertSlide:
                {
                    string title = RequireBounded(args.Get("title", "") ?? "", MaxSlideTitleChars, "slide title", toolName);
                    string body = RequireBounded(args.Get("body", "") ?? "", MaxSlideBodyChars, "slide body", toolName);
                    int requested = ParseInt(args.Get("index", "0"), 0);
                    int index = NormalizeInsertIndex(requested);
                    var slide = pres.Slides.Add(index, Ppt.PpSlideLayout.ppLayoutText);
                    // Placeholders by type, not position: a custom master can
                    // order them differently and title/body would swap.
                    Ppt.Shape titleShape = null, bodyShape = null;
                    try { titleShape = slide.Shapes.Title; } catch { }
                    foreach (Ppt.Shape ph in slide.Shapes.Placeholders)
                    {
                        try
                        {
                            var phType = ph.PlaceholderFormat.Type;
                            if (titleShape == null && (phType == Ppt.PpPlaceholderType.ppPlaceholderTitle
                                || phType == Ppt.PpPlaceholderType.ppPlaceholderCenterTitle))
                                titleShape = ph;
                            else if (bodyShape == null && (phType == Ppt.PpPlaceholderType.ppPlaceholderBody
                                || phType == Ppt.PpPlaceholderType.ppPlaceholderVerticalBody))
                                bodyShape = ph;
                        }
                        catch { }
                    }
                    if (!string.IsNullOrEmpty(title) && titleShape != null)
                    {
                        titleShape.TextFrame.TextRange.Text = title;
                        ApplySlideTextDesign(titleShape, title, true);
                    }
                    if (!string.IsNullOrEmpty(body) && bodyShape != null)
                    {
                        bodyShape.TextFrame.TextRange.Text = body;
                        ApplySlideTextDesign(bodyShape, body, false);
                    }
                    // Design accent bar along the top edge (one accent,
                    // white background: docs/DESIGN-SYSTEM.md).
                    try
                    {
                        var bar = slide.Shapes.AddShape(
                            Office.MsoAutoShapeType.msoShapeRectangle,
                            0, 0, pres.PageSetup.SlideWidth, 6);
                        bar.Fill.ForeColor.RGB = Agent.Database.DesignSystem.OleColor(
                            Agent.Database.DesignSystem.Ppt.AccentBar);
                        bar.Fill.Solid();
                        bar.Line.Visible = Office.MsoTriState.msoFalse;
                        bar.Name = "OMNIX accent bar";
                    }
                    catch { }
                    try
                    {
                        if (_app.ActiveWindow != null) _app.ActiveWindow.View.GotoSlide(slide.SlideIndex);
                    }
                    catch { }
                    break;
                }
                case ToolNames.AddSpeakerNotes:
                {
                    int idx = ParseInt(args.Get("slide", "0"), 0);
                    Ppt.Slide slide = GetSlide(idx);
                    if (slide == null)
                        throw new OmnixException(ErrorCode.CORE_ERROR, "Cannot resolve target slide.", toolName, "Open or select the target slide.");
                    string notes = RequireBounded(args.Get("notes", "") ?? "", MaxSpeakerNotesChars, "speaker notes", toolName);
                    var noteShape = GetNotesBodyShape(slide);
                    if (noteShape == null || noteShape.TextFrame == null)
                        throw new OmnixException(ErrorCode.CORE_ERROR,
                            "Speaker-notes placeholder is unavailable on this slide.", toolName,
                            "Use a presentation/slide layout with a standard notes body placeholder.");
                    noteShape.TextFrame.TextRange.Text = notes;
                    break;
                }
                default:
                    throw new OmnixException(ErrorCode.CORE_ERROR, "Unknown PowerPoint write tool: " + toolName, "", "");
            }
            Logging.Logger.Install("PowerPoint write tool applied: " + toolName);
        }

        /// <summary>Deterministic slide design (DesignSystem.Ppt): title
        /// 32 accent bold, body 20 ink (never below 18), Tahoma/Calibri,
        /// alignment by text script (Persian right / English left).</summary>
        private static void ApplySlideTextDesign(Ppt.Shape shape, string text, bool title)
        {
            try
            {
                if (shape.HasTextFrame != Office.MsoTriState.msoTrue) return;
                bool persian = Agent.Database.DesignSystem.IsPersianText(text);
                var plan = Agent.Database.DesignSystem.Ppt.PlanFor(persian);
                var range = shape.TextFrame.TextRange;
                range.Font.Name = plan.FontName;
                range.Font.Size = title ? plan.TitleFontSizePt : plan.BodyFontSizePt;
                range.Font.Bold = title
                    ? Office.MsoTriState.msoTrue : Office.MsoTriState.msoFalse;
                range.Font.Color.RGB = Agent.Database.DesignSystem.OleColor(
                    title ? plan.TitleColorHex : plan.BodyColorHex);
                range.ParagraphFormat.Alignment = plan.Alignment == "right"
                    ? Ppt.PpParagraphAlignment.ppAlignRight
                    : Ppt.PpParagraphAlignment.ppAlignLeft;
            }
            catch { /* design is cosmetic; text already written */ }
        }

        private Ppt.Slide ResolveActiveSlide()
        {
            try
            {
                var win = _app.ActiveWindow;
                if (win == null) return null;
                return win.View.Slide as Ppt.Slide;
            }
            catch { return null; }
        }

        private Ppt.Slide GetSlide(int indexOneBased)
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) return null;
            if (indexOneBased >= 1 && indexOneBased <= pres.Slides.Count) return pres.Slides[indexOneBased];
            // Only an unspecified index (<=0) means "current slide". An explicit
            // out-of-range index must fail, not silently target the active slide
            // (add_speaker_notes would write notes onto the wrong slide).
            return indexOneBased <= 0 ? ResolveActiveSlide() : null;
        }

        private int NormalizeInsertIndex(int requested)
        {
            int count = ActiveSlideCount();
            if (requested <= 0) return count + 1;
            if (requested > count + 1) throw new ArgumentException("Insertion index is beyond the current slide count + 1. Inspect the presentation; no slide was created.");
            return requested;
        }

        private int ActiveSlideCount()
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            return pres != null ? pres.Slides.Count : 0;
        }

        private static int ParseInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, out v) ? v : fallback;
        }

        private static string RequireBounded(string value, int limit, string label, string toolName)
        {
            value = value ?? "";
            if (value.Length > limit)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    "PowerPoint " + label + " is too large for one AI-approved mutation.",
                    toolName + " " + label + " chars=" + value.Length + "; limit=" + limit + ".",
                    "Split the change into smaller explicit steps.");
            return value;
        }

        private static string GetSlideTitle(Ppt.Slide slide)
        {
            try
            {
                if (slide != null && slide.Shapes.Title != null)
                {
                    var range = slide.Shapes.Title.TextFrame.TextRange;
                    int length = 0;
                    try { length = range.Length; } catch { }
                    if (length > 0)
                        return TextUtil.Truncate(range.Characters(1, Math.Min(length, MaxSlideTitleChars)).Text, MaxSlideTitleChars);
                    return TextUtil.Truncate(range.Text, MaxSlideTitleChars);
                }
            }
            catch { }
            return "(no title)";
        }

        private static Ppt.Shape GetNotesBodyShape(Ppt.Slide slide)
        {
            // No positional fallback: placeholders[2] can be a date/footer
            // placeholder, and notes must never be written there.
            return CapabilityArgs.NotesBodyShape(slide);
        }

        private static string GetNotes(Ppt.Slide slide, int maxChars)
        {
            try
            {
                var shape = GetNotesBodyShape(slide);
                if (shape == null || shape.TextFrame == null) return "";
                var range = shape.TextFrame.TextRange;
                int cap = Math.Max(1, maxChars);
                int length = 0;
                try { length = range.Length; } catch { }
                if (length > 0)
                    return range.Characters(1, Math.Min(length, cap)).Text ?? "";
                return TextUtil.Truncate(range.Text ?? "", cap);
            }
            catch { return ""; }
        }

        private static void AppendShapesText(Ppt.Slide slide, StringBuilder sb, int maxChars)
        {
            if (slide == null || sb == null || maxChars <= 0) return;
            int startLength = sb.Length;
            foreach (Ppt.Shape shape in slide.Shapes)
            {
                if (sb.Length - startLength >= maxChars) break;
                try
                {
                    if (shape.HasTextFrame != Office.MsoTriState.msoTrue ||
                        shape.TextFrame.HasText != Office.MsoTriState.msoTrue)
                        continue;

                    int remaining = Math.Max(1, maxChars - (sb.Length - startLength));
                    var range = shape.TextFrame.TextRange;
                    int length = 0;
                    try { length = range.Length; } catch { }
                    string text;
                    if (length > 0)
                        text = range.Characters(1, Math.Min(length, remaining)).Text ?? "";
                    else
                        text = TextUtil.Truncate(range.Text ?? "", remaining);
                    sb.AppendLine("• [" + shape.Name + "] " + text);
                }
                catch { }
            }
            if (sb.Length - startLength > maxChars)
                sb.Length = startLength + maxChars;
        }
    }
}
