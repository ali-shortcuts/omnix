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
    public sealed class PowerPointHostAdapter : IHostAdapter, IChangeReverter, IRequestScopeIdentityHost, IIndexedHostAdapter, IVisibleOfficeExecutionHost, IOfficeCapabilityHost, IOfficeRibbonHost, IOfficeAccessHost, Agent.IPlanVerificationHost, IStructuralLayoutHost, IDocumentSearchProvider
    {
        private const int MaxSlideTitleChars = 500;
        private const int MaxSlideBodyChars = 20000;
        private const int MaxSpeakerNotesChars = 20000;
        private const int PreviewChars = 4000;

        private readonly Ppt.Application _app;
        private readonly Func<int> _maxChars;
        private Office.IRibbonUI _ribbonUi;
        // Journal snapshot of the slide insertion currently being
        // previewed. The stable SlideID only exists after the slide is
        // inserted, so Apply stamps it into this same snapshot object
        // (the executor journals the preview's snapshot after apply).
        // Without it, Reject matched slides by title — ambiguous in
        // any deck that reuses a title, and impossible for slide.add.
        private JournalSnapshot _pendingNewSlideSnapshot;
        private string _pendingNewSlideArgs;
        // Same stamping pattern for a shape-creating capability: the new
        // shape's stable id is the one id present after apply that was
        // not present at preview (PowerPointFidelity.CreatedShapeId).
        private JournalSnapshot _pendingCreatedShapeSnapshot;
        private string _pendingCreatedShapeArgs;
        // Align/zorder landing values are PowerPoint's: stamp the
        // exact live after-state post-apply so the revert guard is
        // exact (a later user move refuses; a no-op passes).
        private JournalSnapshot _pendingAlignSnapshot;
        private string _pendingAlignArgs;
        // Approved add_speaker_notes target (slide identity, not just
        // index): if slides were inserted/deleted while confirmation
        // was open, the index now names a different slide and Apply
        // must refuse instead of overwriting its notes.
        private string _pendingNotesArgs;
        private int _pendingNotesSlideId;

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
                    if (nested != null && nested["slide"] != null) HostGuards.TryParseIntArg(nested["slide"].ToString(), out slideIndex);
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
                string explicitRaw = null;
                if (toolName == ToolNames.ReadDocumentSection || toolName == ToolNames.CaptureSlideAsImage ||
                    toolName == ToolNames.AddSpeakerNotes)
                    explicitRaw = args.Get("slide", "");
                else if (toolName == ToolNames.InsertSlide && stage == OfficeExecutionStage.Verify)
                    explicitRaw = args.Get("index", "");
                bool explicitIndex = !string.IsNullOrWhiteSpace(explicitRaw);
                if (explicitIndex)
                    HostGuards.TryParseIntArg(explicitRaw.Trim(), out slideIndex);

                // An explicitly named but invalid slide must not
                // silently reveal/select the active slide instead.
                if (slideIndex <= 0 && !explicitIndex)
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
                    HostGuards.TryParseIntArg(args.Get("shape", "0"), out shapeIndex);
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

        public bool TryActivateRibbonTab(string tabIdMso, out string error)
        {
            error = "";
            if (!OfficeRibbonMap.IsActivatableTabId(HostType.PowerPoint, tabIdMso))
            { error = "tab id is not in the governed Office map for PowerPoint"; return false; }
            if (_ribbonUi == null)
            { error = "Ribbon UI is not bound yet (Office has not supplied IRibbonUI)"; return false; }
            try { _ribbonUi.ActivateTabMso(tabIdMso); return true; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        private void ActivateCapabilityRibbonTab(string capability)
        {
            // Exact tab from the governed map (wired control's tab), not a
            // prefix guess: e.g. Excel sort.range -> Data, Word
            // review.accept_one -> Review, PowerPoint transition.set ->
            // Transitions.
            string tab = OfficeRibbonMap.TabIdMsoForCapability(
                HostType.PowerPoint, capability);
            string ignored;
            if (tab.Length > 0) TryActivateRibbonTab(tab, out ignored);
        }

        private void ActivateRelevantRibbonTab(string toolName)
        {
            string tab = null;
            switch (toolName)
            {
                case ToolNames.InsertSlide:
                case ToolNames.SearchDocument: tab = "TabHome"; break;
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

        /// <summary>
        /// search_document: bounded TextRange.Find over every slide's shape
        /// text (including grouped shapes and table cells) and speaker
        /// notes, returning slide/shape coordinates plus a bounded snippet
        /// per hit. Read-only; DocumentSearchPolicy caps bound the count
        /// and output, and duplicate locations are reported once.
        /// </summary>
        public string SearchDocument(string query, int maxResults, int maxChars)
        {
            query = DocumentSearchPolicy.NormalizeQuery(query);
            if (query.Length == 0) return "(empty search query)";
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) return "(no presentation open)";

            int resultCap = DocumentSearchPolicy.ClampResults(maxResults);
            int charCap = DocumentSearchPolicy.ClampOutputChars(maxChars, _maxChars());
            var output = new StringBuilder();
            output.AppendLine(DocumentSearchPolicy.Header("Presentation", query));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int count = 0;
            try
            {
                for (int slideIndex = 1; slideIndex <= pres.Slides.Count &&
                     count < resultCap && output.Length < charCap; slideIndex++)
                {
                    Ppt.Slide slide = pres.Slides[slideIndex];
                    foreach (Ppt.Shape shape in slide.Shapes)
                    {
                        if (count >= resultCap || output.Length >= charCap) break;
                        SearchPowerPointShape(query, slideIndex, shape, 0,
                            seen, output, resultCap, charCap, ref count);
                    }
                    if (count < resultCap && output.Length < charCap)
                    {
                        // Notes body only (never a date/footer placeholder).
                        var noteShape = GetNotesBodyShape(slide);
                        if (noteShape != null)
                            SearchPowerPointText(query,
                                "Slide " + slideIndex + " / speaker notes",
                                SafeShapeTextRange(noteShape),
                                seen, output, resultCap, charCap, ref count);
                    }
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug",
                    "PowerPointHostAdapter.SearchDocument failed", ex);
                if (count == 0) return "(unable to search presentation)";
                DocumentSearchPolicy.AppendBoundedLine(output,
                    "…[search stopped early; results above are partial]", charCap);
            }
            return DocumentSearchPolicy.Finish(output, count, resultCap, charCap);
        }

        private static void SearchPowerPointShape(string query, int slideIndex,
            Ppt.Shape shape, int depth, HashSet<string> seen,
            StringBuilder output, int resultCap, int charCap, ref int count)
        {
            if (shape == null || depth > 4 || count >= resultCap ||
                output.Length >= charCap) return;
            string label = "Slide " + slideIndex + " / " +
                DocumentSearchPolicy.NormalizeInline(SafeShapeName(shape), 100);
            try
            {
                if (shape.Type == Office.MsoShapeType.msoGroup)
                {
                    foreach (Ppt.Shape item in shape.GroupItems)
                    {
                        if (count >= resultCap || output.Length >= charCap) break;
                        SearchPowerPointShape(query, slideIndex, item, depth + 1,
                            seen, output, resultCap, charCap, ref count);
                    }
                    return;
                }
            }
            catch { }
            SearchPowerPointText(query, label, SafeShapeTextRange(shape),
                seen, output, resultCap, charCap, ref count);
            if (count >= resultCap || output.Length >= charCap) return;
            try
            {
                if (shape.HasTable == Office.MsoTriState.msoTrue)
                {
                    var table = shape.Table;
                    for (int row = 1; row <= table.Rows.Count &&
                         count < resultCap && output.Length < charCap; row++)
                        for (int col = 1; col <= table.Columns.Count &&
                             count < resultCap && output.Length < charCap; col++)
                            SearchPowerPointText(query,
                                label + " table R" + row + "C" + col,
                                SafeShapeTextRange(table.Cell(row, col).Shape),
                                seen, output, resultCap, charCap, ref count);
                }
            }
            catch { }
        }

        private static string SafeShapeName(Ppt.Shape shape)
        {
            try { return shape.Name ?? ""; }
            catch { return ""; }
        }

        private static Ppt.TextRange SafeShapeTextRange(Ppt.Shape shape)
        {
            try
            {
                if (shape != null &&
                    shape.HasTextFrame == Office.MsoTriState.msoTrue &&
                    shape.TextFrame.HasText == Office.MsoTriState.msoTrue)
                    return shape.TextFrame.TextRange;
            }
            catch { }
            return null;
        }

        private static void SearchPowerPointText(string query, string label,
            Ppt.TextRange range, HashSet<string> seen, StringBuilder output,
            int resultCap, int charCap, ref int count)
        {
            if (range == null || count >= resultCap || output.Length >= charCap)
                return;
            int after = 0;
            int safety = 0;
            while (count < resultCap && output.Length < charCap && safety++ < 1000)
            {
                Ppt.TextRange hit = null;
                try
                {
                    hit = range.Find(query, after,
                        Office.MsoTriState.msoFalse, Office.MsoTriState.msoFalse);
                }
                catch { hit = null; }
                if (hit == null) break;

                int rangeLength = 0;
                try { rangeLength = range.Length; } catch { }
                int hitStart = Math.Max(1, hit.Start);
                int hitLength = Math.Max(1, hit.Length);
                if (seen.Add(label + "|" + hitStart))
                {
                    int contextStart = Math.Max(1, hitStart - 80);
                    int contextEnd = rangeLength > 0
                        ? Math.Min(rangeLength, hitStart + hitLength + 120)
                        : hitStart + hitLength;
                    int contextLength = Math.Max(1, contextEnd - contextStart + 1);
                    string context = "";
                    try
                    {
                        context = range.Characters(contextStart, contextLength)
                            .Text ?? "";
                    }
                    catch
                    {
                        try { context = hit.Text ?? ""; } catch { context = ""; }
                    }
                    DocumentSearchPolicy.AppendBoundedLine(output,
                        "• " + label + ": " +
                        DocumentSearchPolicy.NormalizeInline(context, 420), charCap);
                    count++;
                }
                int nextAfter = hitStart + hitLength - 1;
                if (nextAfter <= after) nextAfter = after + 1;
                after = nextAfter;
                if (rangeLength > 0 && after >= rangeLength) break;
            }
        }

        public string ReadDocumentMap(int offset)
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) throw new InvalidOperationException("No PowerPoint presentation is open.");
            offset = Math.Max(0, offset);
            int total = pres.Slides.Count, end = Math.Min(total, offset + 20);
            var sb = new StringBuilder();
            int designs = 0;
            try { designs = pres.Designs.Count; } catch { }
            sb.AppendLine("Slides=" + total + "; offset=" + offset
                + "; designs=" + designs
                + "; slideSizePt=" + pres.PageSetup.SlideWidth + "x"
                + pres.PageSetup.SlideHeight);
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
                // Master fidelity: name the design/layout each slide
                // belongs to, so new slides can match the neighbouring
                // master instead of assuming the default theme.
                string layoutName = "", designName = "";
                int followMaster = -1;
                try { layoutName = slide.CustomLayout.Name; } catch { }
                try { designName = slide.Design.Name; } catch { }
                try
                {
                    followMaster = slide.FollowMasterBackground ==
                        Office.MsoTriState.msoTrue ? 1 : 0;
                }
                catch { }
                sb.AppendLine("slide=" + i + "; shapes=" + slide.Shapes.Count
                    + "; design=" + PowerPointFidelity.MapSafe(designName, 60)
                    + "; layout=" + PowerPointFidelity.MapSafe(layoutName, 60)
                    + "; followMasterBackground=" + followMaster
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
            ValidateCapabilityPreviewTarget(argumentsJson);
            var preview = PowerPointCapabilityEngine.Prepare(_app, argumentsJson);
            try
            {
                var derived = WriteTargeting.Derive("PowerPoint", ToolNames.ExecuteOfficeCapability, argumentsJson);
                if (derived.Citations.Count > 0) preview.Citations = derived.Citations;
                preview.TargetLabel = derived.Label;
                // Before-snapshots so Reject can revert exactly this
                // change: text kinds, shape/table/slide state, created
                // shapes, and evidence for a deleted shape. The engines
                // default a missing slide argument to slide 1, so the
                // snapshot must resolve the same slide — resolving the
                // active slide here journalled the wrong target.
                var root = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}");
                string capability = Convert.ToString(root["capability"]).Trim().ToLowerInvariant();
                var args = root["args"] as Newtonsoft.Json.Linq.JObject ?? root;
                int slideIndex = 0;
                slideIndex = PowerPointFidelity.ArgInt(args, "slide", 0);
                var slide = GetSlide(slideIndex > 0 ? slideIndex : 1);
                if (capability == "slide.add")
                {
                    int index = 0;
                    index = PowerPointFidelity.ArgInt(args, "index", 0);
                    if (index < 1) index = ActiveSlideCount() + 1;
                    preview.JournalSnapshot = new JournalSnapshot
                    {
                        Kind = JournalRevertKind.PowerPointNewSlide,
                        SlideIndex = index
                    };
                    _pendingNewSlideSnapshot = preview.JournalSnapshot;
                    _pendingNewSlideArgs = argumentsJson;
                }
                else if (slide != null && (capability == "notes.set" || capability == "notes.clear"))
                {
                    preview.JournalSnapshot = NotesSnapshot(slide,
                        capability == "notes.clear" ? "" : Convert.ToString(args["text"]) ?? "");
                }
                else if (slide != null && capability == "notes.append")
                {
                    // After-guard is the exact appended text; when the
                    // before-notes exceed the capture cap NotesSnapshot
                    // marks the entry truncated, so Reject never
                    // restores a partial before-state.
                    string appended = PowerPointFidelity.AppendNotesText(
                        GetNotes(slide, MaxSpeakerNotesChars),
                        Convert.ToString(args["text"]) ?? "");
                    preview.JournalSnapshot = NotesSnapshot(slide, appended);
                }
                else if (slide != null && (capability == "shape.text" || capability == "table.cell_text"))
                {
                    var shape = ResolveShapeArg(slide, args);
                    if (shape != null)
                    {
                        int row = 0, column = 0;
                        row = PowerPointFidelity.ArgInt(args, "row", 0);
                        column = PowerPointFidelity.ArgInt(args, "column", 0);
                        if (capability == "table.cell_text")
                        {
                            if (row < 1) row = 1;
                            if (column < 1) column = 1;
                        }
                        string beforeText = null;
                        try
                        {
                            beforeText = capability == "table.cell_text"
                                ? shape.Table.Cell(row, column).Shape.TextFrame.TextRange.Text
                                : shape.TextFrame.TextRange.Text;
                        }
                        catch { }
                        if (beforeText != null)
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.PowerPointShapeText,
                                SlideIndex = slide.SlideIndex,
                                SlideId = SafeSlideId(slide),
                                ShapeName = shape.Name,
                                ShapeId = SafeShapeId(shape),
                                TableRow = capability == "table.cell_text" ? row : 0,
                                TableColumn = capability == "table.cell_text" ? column : 0,
                                BeforeText = beforeText,
                                // After-text guard: revert refuses if the
                                // user edited the shape since (Word parity).
                                AfterText = Convert.ToString(args["text"]) ?? "",
                                Truncated = beforeText.Length > 20000
                            };
                    }
                }
                else
                {
                    preview.JournalSnapshot = CaptureStateSnapshot(
                        capability, args, slide);
                    if (preview.JournalSnapshot != null &&
                        preview.JournalSnapshot.Kind ==
                            JournalRevertKind.PowerPointCreatedShape)
                    {
                        _pendingCreatedShapeSnapshot =
                            preview.JournalSnapshot;
                        _pendingCreatedShapeArgs = argumentsJson;
                    }
                    if (preview.JournalSnapshot != null &&
                        (capability == "shape.align" ||
                         capability == "shape.zorder"))
                    {
                        _pendingAlignSnapshot = preview.JournalSnapshot;
                        _pendingAlignArgs = argumentsJson;
                    }
                }
            }
            catch { /* targeting/snapshot is best-effort; preview still valid */ }
            return preview;
        }

        /// <summary>Live-target checks the pure preview cannot make:
        /// a slide index past the end of the deck and a notes.append
        /// that would exceed the notes cap must fail BEFORE the user
        /// confirms, not at apply after approval.</summary>
        private void ValidateCapabilityPreviewTarget(string argumentsJson)
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) return; // engine Prepare reports it
            Newtonsoft.Json.Linq.JObject root;
            try
            {
                root = OMNIX.Core.AiGateway.Http.ProviderProtocol
                    .ParseObjectBounded(argumentsJson ?? "{}");
            }
            catch { return; } // engine Prepare reports invalid JSON
            string capability = Convert.ToString(root["capability"])
                .Trim().ToLowerInvariant();
            var args = root["args"] as Newtonsoft.Json.Linq.JObject;
            if (args == null) return;
            int slideIndex = PowerPointFidelity.ArgInt(args, "slide", 0);
            if (PowerPointFidelity.HasArg(args, "slide") &&
                (slideIndex < 1 || slideIndex > pres.Slides.Count))
                throw new ArgumentException("slide must be between 1 and " +
                    pres.Slides.Count + ".");
            if (capability != "notes.append") return;
            var textToken = args["text"];
            if (textToken == null ||
                textToken.Type != Newtonsoft.Json.Linq.JTokenType.String)
                return; // DescribePreview judges the text argument
            var slide = GetSlide(slideIndex > 0 ? slideIndex : 1);
            var notes = slide == null ? null : GetNotesBodyShape(slide);
            if (notes == null || notes.TextFrame == null) return;
            int existing = 0;
            try { existing = notes.TextFrame.TextRange.Length; }
            catch { return; }
            if (existing + ((string)textToken).Length + 1 >
                    MaxSpeakerNotesChars)
                throw new ArgumentException(
                    "Speaker notes would exceed " +
                    MaxSpeakerNotesChars + " characters.");
        }

        /// <summary>Resolve the shape argument exactly as the capability
        /// engines do: a number is a 1-based index, anything else a name.</summary>
        private static Ppt.Shape ResolveShapeArg(Ppt.Slide slide,
            Newtonsoft.Json.Linq.JObject args)
        {
            if (slide == null || args == null) return null;
            string raw = Convert.ToString(args["shape"]);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();
            int index;
            try
            {
                if (PowerPointFidelity.TryShapeIndex(raw, out index))
                    return index >= 1 && index <= slide.Shapes.Count
                        ? slide.Shapes[index] : null;
                return slide.Shapes[raw];
            }
            catch { return null; }
        }

        private static string OleText(int rgb)
        {
            return rgb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static int TriState(Office.MsoTriState value)
        {
            // msoMixed is unknown (-1), never "no": capturing mixed
            // bold/visibility as 0 made revert restore uniform off
            // and report success.
            if (value == Office.MsoTriState.msoTrue) return 1;
            if (value == Office.MsoTriState.msoFalse) return 0;
            return -1;
        }

        private static Office.MsoTriState TriStateOf(int value)
        {
            return value == 1 ? Office.MsoTriState.msoTrue
                : Office.MsoTriState.msoFalse;
        }

        /// <summary>Capture the shape-state subset OMNIX capabilities can
        /// change. Every property is best-effort: an unreadable field
        /// stays unknown (-1/null) and therefore can never satisfy the
        /// revert guard, instead of guessing a value.</summary>
        private static JournalPptShapeState CaptureShapeState(Ppt.Shape shape)
        {
            var state = new JournalPptShapeState();
            if (shape == null) return state;
            try { state.Name = shape.Name; } catch { }
            try
            {
                state.Left = shape.Left; state.Top = shape.Top;
                state.Width = shape.Width; state.Height = shape.Height;
                state.Rotation = shape.Rotation;
            }
            catch { }
            try { state.Visible = TriState(shape.Visible); } catch { }
            try { state.LockAspect = TriState(shape.LockAspectRatio); } catch { }
            try { state.ShadowVisible = TriState(shape.Shadow.Visible); } catch { }
            try { state.HorizontalFlip = TriState(shape.HorizontalFlip); } catch { }
            try { state.VerticalFlip = TriState(shape.VerticalFlip); } catch { }
            try { state.ZOrderPosition = shape.ZOrderPosition; } catch { }
            try
            {
                state.FillType = (int)shape.Fill.Type;
                if (shape.Fill.Type == Office.MsoFillType.msoFillSolid)
                    state.FillColorOle = OleText(shape.Fill.ForeColor.RGB);
                state.FillTransparency = shape.Fill.Transparency;
            }
            catch { }
            // Separate tries: an unreadable line colour (no line)
            // must not also lose the captured line weight/visibility.
            try { state.LineVisible = TriState(shape.Line.Visible); }
            catch { }
            try { state.LineColorOle = OleText(shape.Line.ForeColor.RGB); }
            catch { }
            try { state.LineWeight = shape.Line.Weight; }
            catch { }
            try
            {
                if (shape.HasTextFrame == Office.MsoTriState.msoTrue)
                {
                    var range = shape.TextFrame.TextRange;
                    try { state.FontName = range.Font.Name; } catch { }
                    try
                    {
                        state.FontNameComplexScript =
                            range.Font.NameComplexScript;
                    }
                    catch { }
                    try { state.FontSize = range.Font.Size; } catch { }
                    try { state.Bold = TriState(range.Font.Bold); } catch { }
                    try { state.Italic = TriState(range.Font.Italic); } catch { }
                    try { state.FontColorOle = OleText(range.Font.Color.RGB); } catch { }
                    try { state.Alignment = (int)range.ParagraphFormat.Alignment; } catch { }
                    try
                    {
                        state.BulletVisible =
                            TriState(range.ParagraphFormat.Bullet.Visible);
                    }
                    catch { }
                    try { state.AutoSize = (int)shape.TextFrame2.AutoSize; } catch { }
                    try
                    {
                        state.MarginLeft = shape.TextFrame.MarginLeft;
                        state.MarginRight = shape.TextFrame.MarginRight;
                        state.MarginTop = shape.TextFrame.MarginTop;
                        state.MarginBottom = shape.TextFrame.MarginBottom;
                    }
                    catch { }
                }
            }
            catch { }
            try
            {
                var action = shape.ActionSettings[
                    Ppt.PpMouseActivation.ppMouseClick];
                state.HyperlinkAddress =
                    action.Action == Ppt.PpActionType.ppActionHyperlink &&
                    action.Hyperlink != null
                        ? action.Hyperlink.Address ?? "" : "";
            }
            catch { }
            try { state.AlternativeText = shape.AlternativeText ?? ""; }
            catch { }
            state.TextDirection =
                OfficeCapabilityPowerPoint.ReadTextDirection(shape);
            try
            {
                if (shape.Type == Office.MsoShapeType.msoPicture ||
                    shape.Type == Office.MsoShapeType.msoLinkedPicture)
                {
                    state.CropLeft = shape.PictureFormat.CropLeft;
                    state.CropRight = shape.PictureFormat.CropRight;
                    state.CropTop = shape.PictureFormat.CropTop;
                    state.CropBottom = shape.PictureFormat.CropBottom;
                }
            }
            catch { }
            try
            {
                if (shape.HasChart == Office.MsoTriState.msoTrue)
                {
                    object chart = shape.Chart;
                    state.ChartHasTitle = Convert.ToBoolean(
                        ChartMember(chart, "HasTitle")) ? 1 : 0;
                    state.ChartTitle = state.ChartHasTitle == 1
                        ? Convert.ToString(ChartMember(
                            ChartMember(chart, "ChartTitle"), "Text")) ?? ""
                        : "";
                    state.ChartHasLegend = Convert.ToBoolean(
                        ChartMember(chart, "HasLegend")) ? 1 : 0;
                    if (state.ChartHasLegend == 1)
                        state.ChartLegendPosition = Convert.ToInt32(
                            ChartMember(ChartMember(chart, "Legend"),
                                "Position"));
                    state.ChartType = Convert.ToInt32(
                        ChartMember(chart, "ChartType"));
                    var series = ChartMember(chart, "SeriesCollection")
                        as Office.SeriesCollection;
                    if (series != null && series.Count > 0)
                    {
                        bool labels = series.Item(1).HasDataLabels;
                        bool mixed = false;
                        for (int i = 2; i <= series.Count; i++)
                            if (series.Item(i).HasDataLabels != labels)
                                mixed = true;
                        // Mixed series have no single before-value to
                        // restore; unknown (-1) refuses the revert.
                        if (!mixed)
                            state.ChartDataLabels = labels ? 1 : 0;
                    }
                }
            }
            catch { }
            return state;
        }

        private static object ChartMember(object target, string name)
        {
            return target.GetType().InvokeMember(name,
                System.Reflection.BindingFlags.GetProperty, null, target,
                null);
        }

        private static void ChartMemberSet(object target, string name,
                                           object value)
        {
            target.GetType().InvokeMember(name,
                System.Reflection.BindingFlags.SetProperty, null, target,
                new[] { value });
        }

        private static JournalPptTableState CaptureTableState(Ppt.Shape shape)
        {
            if (shape == null ||
                shape.HasTable != Office.MsoTriState.msoTrue) return null;
            var table = shape.Table;
            var state = new JournalPptTableState
            {
                Rows = table.Rows.Count,
                Columns = table.Columns.Count,
                CellTexts = new List<string>(),
                RowHeights = new List<double>(),
                ColumnWidths = new List<double>()
            };
            for (int r = 1; r <= state.Rows; r++)
            {
                try { state.RowHeights.Add(table.Rows[r].Height); }
                catch { state.RowHeights.Add(-1); }
                for (int c = 1; c <= state.Columns; c++)
                {
                    string text = "";
                    try
                    {
                        text = table.Cell(r, c).Shape.TextFrame
                            .TextRange.Text ?? "";
                    }
                    catch { }
                    state.CellTexts.Add(text);
                }
            }
            for (int c = 1; c <= state.Columns; c++)
            {
                try { state.ColumnWidths.Add(table.Columns[c].Width); }
                catch { state.ColumnWidths.Add(-1); }
            }
            try
            {
                state.HorzBanding = table.HorizBanding ? 1 : 0;
                state.VertBanding = table.VertBanding ? 1 : 0;
                state.FirstRow = table.FirstRow ? 1 : 0;
                state.LastRow = table.LastRow ? 1 : 0;
                state.FirstColumn = table.FirstCol ? 1 : 0;
                state.LastColumn = table.LastCol ? 1 : 0;
            }
            catch { }
            return state;
        }

        private JournalPptSlideState CaptureSlideState(Ppt.Slide slide)
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            var state = new JournalPptSlideState();
            if (pres != null)
            {
                try
                {
                    state.SlideWidth = pres.PageSetup.SlideWidth;
                    state.SlideHeight = pres.PageSetup.SlideHeight;
                }
                catch { }
            }
            if (slide == null) return state;
            try { state.DesignName = slide.Design.Name; } catch { }
            try
            {
                state.LayoutName = slide.CustomLayout.Name;
                var layouts = slide.Master.CustomLayouts;
                for (int i = 1; i <= layouts.Count; i++)
                    if (string.Equals(layouts[i].Name, state.LayoutName,
                            StringComparison.Ordinal))
                    { state.LayoutIndex = i; break; }
            }
            catch { }
            try
            {
                state.FollowMasterBackground =
                    TriState(slide.FollowMasterBackground);
            }
            catch { }
            try
            {
                state.FollowMasterGraphics =
                    TriState(slide.DisplayMasterShapes);
            }
            catch { }
            try
            {
                state.BackgroundFillType = (int)slide.Background.Fill.Type;
                if (slide.Background.Fill.Type ==
                        Office.MsoFillType.msoFillSolid)
                    state.BackgroundColorOle =
                        OleText(slide.Background.Fill.ForeColor.RGB);
            }
            catch { }
            try
            {
                state.Hidden = TriState(slide.SlideShowTransition.Hidden);
            }
            catch { }
            try
            {
                state.FooterVisible =
                    TriState(slide.HeadersFooters.Footer.Visible);
                state.FooterText =
                    slide.HeadersFooters.Footer.Text ?? "";
                state.SlideNumberVisible =
                    TriState(slide.HeadersFooters.SlideNumber.Visible);
            }
            catch { }
            try
            {
                var notes = CapabilityArgs.NotesBodyShape(slide);
                if (notes != null && notes.HasTextFrame ==
                        Office.MsoTriState.msoTrue)
                {
                    state.NotesAlignment = (int)notes.TextFrame
                        .TextRange.ParagraphFormat.Alignment;
                    state.NotesTextDirection =
                        OfficeCapabilityPowerPoint.ReadTextDirection(notes);
                }
            }
            catch { }
            return state;
        }

        /// <summary>Before-snapshot for the state/created/deleted shape,
        /// table and slide capabilities (PowerPointFidelity.Classify).
        /// Returns null when the target cannot be resolved — the preview
        /// stays valid and Reject stays honestly disabled.</summary>
        private JournalSnapshot CaptureStateSnapshot(string capability,
            Newtonsoft.Json.Linq.JObject args, Ppt.Slide slide)
        {
            var need = PowerPointFidelity.Classify(capability);
            if (need == PowerPointFidelity.SnapshotNeed.None) return null;
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null) return null;

            if (need == PowerPointFidelity.SnapshotNeed.SlideState)
            {
                // presentation.size has no slide target; the rest do.
                if (capability != "presentation.size" && slide == null)
                    return null;
                var before = CaptureSlideState(slide);
                var after = PowerPointFidelity.ExpectedSlideAfter(
                    before, capability, args);
                if (after == null) return null;
                bool truncated = false;
                if (capability == "slide.background")
                {
                    after.BackgroundFillType =
                        (int)Office.MsoFillType.msoFillSolid;
                    try
                    {
                        after.BackgroundColorOle = OleText(
                            CapabilityArgs.ColorOle(
                                Convert.ToString(args["color"]) ?? ""));
                    }
                    catch { truncated = true; }
                    if (!PowerPointFidelity.CanRestoreSlideBackground(before))
                        truncated = true;
                }
                if (capability == "slide.layout" && slide != null)
                {
                    try
                    {
                        var layouts = slide.Master.CustomLayouts;
                        if (after.LayoutIndex >= 1 &&
                            after.LayoutIndex <= layouts.Count)
                            after.LayoutName = layouts[after.LayoutIndex].Name;
                        else truncated = true;
                    }
                    catch { truncated = true; }
                    if (before.LayoutIndex < 1) truncated = true;
                }
                if (capability == "slide.layout_by_name" && slide != null)
                {
                    try
                    {
                        var layouts = slide.Master.CustomLayouts;
                        int matches = 0;
                        for (int i = 1; i <= layouts.Count; i++)
                            if (string.Equals(layouts[i].Name,
                                    after.LayoutName,
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                after.LayoutIndex = i;
                                after.LayoutName = layouts[i].Name;
                                matches++;
                            }
                        if (matches != 1) truncated = true;
                    }
                    catch { truncated = true; }
                    if (before.LayoutIndex < 1) truncated = true;
                }
                if (capability == "notes.direction" && slide != null &&
                    after.NotesTextDirection == -2)
                {
                    // direction=auto: stamp the concrete expectation
                    // resolved from the current notes script.
                    string resolved = PowerPointFidelity.ResolveDirection(
                        "auto", GetNotes(slide, MaxSpeakerNotesChars));
                    after.NotesTextDirection = resolved == "rtl" ? 1 : 0;
                    after.NotesAlignment = resolved == "rtl" ? 3 : 1;
                }
                return new JournalSnapshot
                {
                    Kind = JournalRevertKind.PowerPointSlideState,
                    CapabilityId = capability,
                    SlideIndex = slide != null ? slide.SlideIndex : 0,
                    SlideId = slide != null ? SafeSlideId(slide) : 0,
                    ChangedFields =
                        PowerPointFidelity.SlideChangedFields(capability),
                    SlideBefore = before,
                    SlideAfter = after,
                    Truncated = truncated
                };
            }

            if (slide == null) return null;

            if (need == PowerPointFidelity.SnapshotNeed.CreatedShape)
            {
                var ids = new List<int>();
                foreach (Ppt.Shape existing in slide.Shapes)
                    ids.Add(SafeShapeId(existing));
                return new JournalSnapshot
                {
                    Kind = JournalRevertKind.PowerPointCreatedShape,
                    CapabilityId = capability,
                    SlideIndex = slide.SlideIndex,
                    SlideId = SafeSlideId(slide),
                    ExistingShapeIds = ids,
                    // Until Apply stamps the created shape's id, there
                    // is nothing safe to delete.
                    Truncated = ids.Count > 2000
                };
            }

            var shape = ResolveShapeArg(slide, args);
            if (shape == null) return null;

            if (need == PowerPointFidelity.SnapshotNeed.DeletedShape)
            {
                // Evidence only: a deleted shape (type, fill, text,
                // grouping, animation) cannot be faithfully recreated
                // from a state snapshot, so Reject stays disabled and
                // the captured state is there for manual recovery.
                string text = null;
                try
                {
                    if (shape.HasTextFrame == Office.MsoTriState.msoTrue)
                        text = shape.TextFrame.TextRange.Text;
                }
                catch { }
                return new JournalSnapshot
                {
                    Kind = JournalRevertKind.PowerPointShapeState,
                    CapabilityId = capability,
                    SlideIndex = slide.SlideIndex,
                    SlideId = SafeSlideId(slide),
                    ShapeName = shape.Name,
                    ShapeId = SafeShapeId(shape),
                    ShapeBefore = CaptureShapeState(shape),
                    BeforeText = text,
                    Truncated = true
                };
            }

            if (need == PowerPointFidelity.SnapshotNeed.TableState)
            {
                var before = CaptureTableState(shape);
                if (before == null) return null;
                var after = PowerPointFidelity.ExpectedTableAfter(
                    before, capability, args);
                if (after == null) return null;
                int row = 0, column = 0;
                row = PowerPointFidelity.ArgInt(args, "row", 0);
                column = PowerPointFidelity.ArgInt(args, "column", 0);
                bool truncated = before.CellTexts.Count > 400;
                int totalChars = 0;
                foreach (string cellText in before.CellTexts)
                    totalChars += cellText == null ? 0 : cellText.Length;
                if (totalChars > 20000) truncated = true;
                return new JournalSnapshot
                {
                    Kind = JournalRevertKind.PowerPointTableState,
                    CapabilityId = capability,
                    SlideIndex = slide.SlideIndex,
                    SlideId = SafeSlideId(slide),
                    ShapeName = shape.Name,
                    ShapeId = SafeShapeId(shape),
                    TableRow = capability == "table.delete_row" ||
                        capability == "table.row_height" ? row : 0,
                    TableColumn = capability == "table.delete_column" ||
                        capability == "table.column_width" ? column : 0,
                    TableBefore = before,
                    TableAfter = after,
                    Truncated = truncated
                };
            }

            // ShapeState (including table.cell_format, whose target is
            // the cell's shape).
            int cellRow = 0, cellColumn = 0;
            Ppt.Shape target = shape;
            if (capability == "table.cell_format")
            {
                cellRow = PowerPointFidelity.ArgInt(args, "row", 0);
                cellColumn = PowerPointFidelity.ArgInt(args, "column", 0);
                if (cellRow < 1) cellRow = 1;
                if (cellColumn < 1) cellColumn = 1;
                try
                {
                    target = shape.Table.Cell(cellRow, cellColumn).Shape;
                }
                catch { return null; }
            }
            var shapeBefore = CaptureShapeState(target);
            var shapeAfter = PowerPointFidelity.ExpectedShapeAfter(
                shapeBefore, capability, args);
            if (capability == "text.direction" && shapeAfter != null &&
                shapeAfter.TextDirection == -2)
            {
                string sample = "";
                try
                {
                    sample = target.TextFrame.TextRange.Text ?? "";
                }
                catch { }
                string resolved = PowerPointFidelity.ResolveDirection(
                    "auto", sample);
                shapeAfter.TextDirection = resolved == "rtl" ? 1 : 0;
                shapeAfter.Alignment = resolved == "rtl" ? 3 : 1;
            }
            var changed = PowerPointFidelity.ShapeChangedFields(
                capability, args);
            if (shapeAfter == null || changed.Count == 0) return null;
            bool shapeTruncated = false;
            // Convert requested #RRGGBB colours to the OLE text
            // PowerPoint reports, and record the fill/line side effects
            // the engines apply (Solid() / visible line).
            try
            {
                if (changed.Contains("FillColorOle"))
                {
                    shapeAfter.FillColorOle = OleText(CapabilityArgs.ColorOle(
                        Convert.ToString(args["fillColor"]) ?? ""));
                    shapeAfter.FillType =
                        (int)Office.MsoFillType.msoFillSolid;
                    // A gradient/picture/pattern fill cannot be restored
                    // from a colour; evidence only.
                    if (shapeBefore.FillType !=
                            (int)Office.MsoFillType.msoFillSolid &&
                        shapeBefore.FillType !=
                            (int)Office.MsoFillType.msoFillBackground)
                        shapeTruncated = true;
                }
                if (changed.Contains("LineColorOle"))
                {
                    shapeAfter.LineColorOle = OleText(CapabilityArgs.ColorOle(
                        Convert.ToString(args["lineColor"]) ?? ""));
                    shapeAfter.LineVisible = 1;
                }
                if (changed.Contains("FontColorOle"))
                {
                    string key = capability == "text.font"
                        ? "color" : "fontColor";
                    shapeAfter.FontColorOle = OleText(CapabilityArgs.ColorOle(
                        Convert.ToString(args[key]) ?? ""));
                }
            }
            catch { shapeTruncated = true; }
            return new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointShapeState,
                CapabilityId = capability,
                SlideIndex = slide.SlideIndex,
                SlideId = SafeSlideId(slide),
                ShapeName = shape.Name,
                ShapeId = SafeShapeId(shape),
                TableRow = cellRow,
                TableColumn = cellColumn,
                ChangedFields = changed,
                ShapeBefore = shapeBefore,
                ShapeAfter = shapeAfter,
                Truncated = shapeTruncated
            };
        }

        /// <summary>Fail closed BEFORE mutating when a before-state
        /// field is unknown/corrupt (unreadable at capture, or a
        /// tampered journal): restoring field-by-field and throwing
        /// halfway (e.g. int.Parse on a colour) leaves a partial
        /// revert whose guard can never match again. Returns an error
        /// message, or null when every changed field is restorable.</summary>
        private static string ValidateRestoreShapeFields(
            JournalPptShapeState before, IList<string> changedFields)
        {
            if (before == null || changedFields == null ||
                changedFields.Count == 0)
                return "No before-state exists for this change.";
            foreach (string field in changedFields)
            {
                bool ok;
                int ole;
                switch (field)
                {
                    case "Name":
                        ok = !string.IsNullOrEmpty(before.Name); break;
                    case "Left": ok = IsFinite(before.Left); break;
                    case "Top": ok = IsFinite(before.Top); break;
                    case "Width":
                        ok = IsFinite(before.Width) && before.Width > 0;
                        break;
                    case "Height":
                        ok = IsFinite(before.Height) && before.Height > 0;
                        break;
                    case "Rotation": ok = IsFinite(before.Rotation); break;
                    case "Visible": ok = IsTri(before.Visible); break;
                    case "LockAspect": ok = IsTri(before.LockAspect); break;
                    case "ShadowVisible":
                        ok = IsTri(before.ShadowVisible); break;
                    case "HorizontalFlip":
                        ok = IsTri(before.HorizontalFlip); break;
                    case "VerticalFlip":
                        ok = IsTri(before.VerticalFlip); break;
                    case "FillType":
                        ok = before.FillType ==
                                (int)Office.MsoFillType.msoFillBackground ||
                            (before.FillType ==
                                (int)Office.MsoFillType.msoFillSolid &&
                             int.TryParse(before.FillColorOle, out ole));
                        break;
                    case "FillColorOle":
                        // No-fill before state has no colour to parse;
                        // FillType restore (background) covers it.
                        ok = before.FillType ==
                                (int)Office.MsoFillType.msoFillBackground ||
                            int.TryParse(before.FillColorOle, out ole);
                        break;
                    case "FillTransparency":
                        ok = before.FillTransparency >= 0 &&
                            before.FillTransparency <= 1; break;
                    case "LineVisible": ok = IsTri(before.LineVisible); break;
                    case "LineColorOle":
                        ok = int.TryParse(before.LineColorOle, out ole);
                        break;
                    case "LineWeight": ok = before.LineWeight >= 0; break;
                    case "FontName":
                        ok = !string.IsNullOrEmpty(before.FontName); break;
                    case "FontNameComplexScript":
                        ok = !string.IsNullOrEmpty(
                            before.FontNameComplexScript); break;
                    case "FontSize": ok = before.FontSize > 0; break;
                    case "Bold": ok = IsTri(before.Bold); break;
                    case "Italic": ok = IsTri(before.Italic); break;
                    case "FontColorOle":
                        ok = int.TryParse(before.FontColorOle, out ole);
                        break;
                    case "Alignment":
                        ok = before.Alignment >= 1 &&
                            before.Alignment <= 7; break;
                    case "BulletVisible":
                        ok = IsTri(before.BulletVisible); break;
                    case "AutoSize":
                        ok = before.AutoSize >= 0 &&
                            before.AutoSize <= 2; break;
                    case "MarginLeft": ok = before.MarginLeft >= 0; break;
                    case "MarginRight": ok = before.MarginRight >= 0; break;
                    case "MarginTop": ok = before.MarginTop >= 0; break;
                    case "MarginBottom":
                        ok = before.MarginBottom >= 0; break;
                    case "ZOrderPosition":
                        ok = before.ZOrderPosition >= 1; break;
                    case "AlternativeText":
                        ok = before.AlternativeText != null; break;
                    case "TextDirection":
                        ok = IsTri(before.TextDirection); break;
                    case "CropLeft": ok = before.CropLeft >= 0; break;
                    case "CropRight": ok = before.CropRight >= 0; break;
                    case "CropTop": ok = before.CropTop >= 0; break;
                    case "CropBottom": ok = before.CropBottom >= 0; break;
                    case "ChartHasTitle":
                        ok = IsTri(before.ChartHasTitle) &&
                            (before.ChartHasTitle == 0 ||
                             before.ChartTitle != null); break;
                    case "ChartTitle":
                        ok = IsTri(before.ChartHasTitle) &&
                            (before.ChartHasTitle == 0 ||
                             before.ChartTitle != null); break;
                    case "ChartHasLegend":
                        ok = IsTri(before.ChartHasLegend); break;
                    case "ChartLegendPosition":
                        // No legend before: position is moot once the
                        // legend is hidden again.
                        ok = before.ChartHasLegend == 0 ||
                            before.ChartLegendPosition == -4107 ||
                            before.ChartLegendPosition == -4160 ||
                            before.ChartLegendPosition == -4131 ||
                            before.ChartLegendPosition == -4152; break;
                    case "ChartType": ok = before.ChartType != 0; break;
                    case "ChartDataLabels":
                        ok = IsTri(before.ChartDataLabels); break;
                    case "HyperlinkAddress":
                        ok = before.HyperlinkAddress != null; break;
                    default: ok = false; break;
                }
                if (!ok)
                    return "The before-state for " + field +
                        " was not captured; not reverting.";
            }
            return null;
        }

        /// <summary>Slide-state analogue of
        /// ValidateRestoreShapeFields: refuse before mutating when a
        /// changed field's before-value is unknown/corrupt.</summary>
        private static string ValidateRestoreSlideFields(
            JournalPptSlideState before, IList<string> changedFields)
        {
            if (before == null || changedFields == null ||
                changedFields.Count == 0)
                return "No before-state exists for this change.";
            foreach (string field in changedFields)
            {
                bool ok;
                int ole;
                switch (field)
                {
                    case "LayoutName":
                        ok = !string.IsNullOrEmpty(before.LayoutName);
                        break;
                    case "LayoutIndex": ok = before.LayoutIndex >= 1; break;
                    case "FollowMasterBackground":
                        ok = IsTri(before.FollowMasterBackground); break;
                    case "BackgroundFillType":
                    case "BackgroundColorOle":
                        ok = before.FollowMasterBackground == 1 ||
                            before.BackgroundFillType ==
                                (int)Office.MsoFillType.msoFillBackground ||
                            int.TryParse(before.BackgroundColorOle,
                                out ole);
                        break;
                    case "Hidden": ok = IsTri(before.Hidden); break;
                    case "FollowMasterGraphics":
                        ok = IsTri(before.FollowMasterGraphics); break;
                    case "FooterVisible":
                        ok = IsTri(before.FooterVisible) &&
                            before.FooterText != null; break;
                    case "FooterText":
                        ok = before.FooterText != null &&
                            IsTri(before.FooterVisible); break;
                    case "SlideNumberVisible":
                        ok = IsTri(before.SlideNumberVisible); break;
                    case "NotesAlignment":
                        ok = before.NotesAlignment >= 1 &&
                            before.NotesAlignment <= 7 &&
                            IsTri(before.NotesTextDirection); break;
                    case "NotesTextDirection":
                        ok = IsTri(before.NotesTextDirection) &&
                            before.NotesAlignment >= 1 &&
                            before.NotesAlignment <= 7; break;
                    case "SlideWidth":
                        ok = IsFinite(before.SlideWidth) &&
                            before.SlideWidth > 0; break;
                    case "SlideHeight":
                        ok = IsFinite(before.SlideHeight) &&
                            before.SlideHeight > 0; break;
                    default: ok = false; break;
                }
                if (!ok)
                    return "The before-state for " + field +
                        " was not captured; not reverting.";
            }
            return null;
        }

        private static bool IsTri(int value)
        {
            return value == 0 || value == 1;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// <summary>Write back exactly the changed fields from the
        /// before-state. The caller has already verified the after-guard.</summary>
        private static void RestoreShapeFields(Ppt.Shape shape,
            JournalPptShapeState before, IList<string> changedFields)
        {
            foreach (string field in changedFields)
            {
                switch (field)
                {
                    case "Name": shape.Name = before.Name; break;
                    case "Left": shape.Left = (float)before.Left; break;
                    case "Top": shape.Top = (float)before.Top; break;
                    case "Width": shape.Width = (float)before.Width; break;
                    case "Height": shape.Height = (float)before.Height; break;
                    case "Rotation": shape.Rotation = (float)before.Rotation; break;
                    case "Visible": shape.Visible = TriStateOf(before.Visible); break;
                    case "LockAspect":
                        shape.LockAspectRatio = TriStateOf(before.LockAspect);
                        break;
                    case "ShadowVisible":
                        shape.Shadow.Visible = TriStateOf(before.ShadowVisible);
                        break;
                    case "HorizontalFlip":
                        if (TriState(shape.HorizontalFlip) != before.HorizontalFlip)
                            shape.Flip(Office.MsoFlipCmd.msoFlipHorizontal);
                        break;
                    case "VerticalFlip":
                        if (TriState(shape.VerticalFlip) != before.VerticalFlip)
                            shape.Flip(Office.MsoFlipCmd.msoFlipVertical);
                        break;
                    case "FillType":
                        if (before.FillType ==
                                (int)Office.MsoFillType.msoFillBackground)
                            shape.Fill.Background();
                        else if (before.FillType ==
                                (int)Office.MsoFillType.msoFillSolid &&
                            !string.IsNullOrEmpty(before.FillColorOle))
                        {
                            shape.Fill.ForeColor.RGB =
                                int.Parse(before.FillColorOle);
                            shape.Fill.Solid();
                        }
                        break;
                    case "FillColorOle":
                        if (!string.IsNullOrEmpty(before.FillColorOle))
                        {
                            shape.Fill.ForeColor.RGB =
                                int.Parse(before.FillColorOle);
                            shape.Fill.Solid();
                        }
                        break;
                    case "FillTransparency":
                        shape.Fill.Transparency =
                            (float)before.FillTransparency;
                        break;
                    case "LineVisible":
                        shape.Line.Visible = TriStateOf(before.LineVisible);
                        break;
                    case "LineColorOle":
                        if (!string.IsNullOrEmpty(before.LineColorOle))
                            shape.Line.ForeColor.RGB =
                                int.Parse(before.LineColorOle);
                        break;
                    case "LineWeight":
                        shape.Line.Weight = (float)before.LineWeight;
                        break;
                    case "FontName":
                        shape.TextFrame.TextRange.Font.Name = before.FontName;
                        break;
                    case "FontNameComplexScript":
                        shape.TextFrame.TextRange.Font.NameComplexScript =
                            before.FontNameComplexScript;
                        break;
                    case "FontSize":
                        shape.TextFrame.TextRange.Font.Size =
                            (float)before.FontSize;
                        break;
                    case "Bold":
                        shape.TextFrame.TextRange.Font.Bold =
                            TriStateOf(before.Bold);
                        break;
                    case "Italic":
                        shape.TextFrame.TextRange.Font.Italic =
                            TriStateOf(before.Italic);
                        break;
                    case "FontColorOle":
                        if (!string.IsNullOrEmpty(before.FontColorOle))
                            shape.TextFrame.TextRange.Font.Color.RGB =
                                int.Parse(before.FontColorOle);
                        break;
                    case "Alignment":
                        shape.TextFrame.TextRange.ParagraphFormat.Alignment =
                            (Ppt.PpParagraphAlignment)before.Alignment;
                        break;
                    case "BulletVisible":
                        shape.TextFrame.TextRange.ParagraphFormat.Bullet
                            .Visible = TriStateOf(before.BulletVisible);
                        break;
                    case "AutoSize":
                        shape.TextFrame2.AutoSize =
                            (Office.MsoAutoSize)before.AutoSize;
                        break;
                    case "MarginLeft":
                        shape.TextFrame.MarginLeft = (float)before.MarginLeft;
                        break;
                    case "MarginRight":
                        shape.TextFrame.MarginRight = (float)before.MarginRight;
                        break;
                    case "MarginTop":
                        shape.TextFrame.MarginTop = (float)before.MarginTop;
                        break;
                    case "MarginBottom":
                        shape.TextFrame.MarginBottom =
                            (float)before.MarginBottom;
                        break;
                    case "ZOrderPosition":
                    {
                        int guard = 0;
                        while (shape.ZOrderPosition > before.ZOrderPosition &&
                               guard++ < 2000)
                            shape.ZOrder(Office.MsoZOrderCmd.msoSendBackward);
                        guard = 0;
                        while (shape.ZOrderPosition < before.ZOrderPosition &&
                               guard++ < 2000)
                            shape.ZOrder(Office.MsoZOrderCmd.msoBringForward);
                        break;
                    }
                    case "AlternativeText":
                        shape.AlternativeText = before.AlternativeText ?? "";
                        break;
                    case "TextDirection":
                        try
                        {
                            shape.TextFrame2.TextRange.ParagraphFormat
                                .TextDirection = before.TextDirection == 1
                                    ? Office.MsoTextDirection
                                        .msoTextDirectionRightToLeft
                                    : Office.MsoTextDirection
                                        .msoTextDirectionLeftToRight;
                        }
                        catch { }
                        break;
                    case "CropLeft":
                        if (before.CropLeft >= 0)
                            shape.PictureFormat.CropLeft =
                                (float)before.CropLeft;
                        break;
                    case "CropRight":
                        if (before.CropRight >= 0)
                            shape.PictureFormat.CropRight =
                                (float)before.CropRight;
                        break;
                    case "CropTop":
                        if (before.CropTop >= 0)
                            shape.PictureFormat.CropTop =
                                (float)before.CropTop;
                        break;
                    case "CropBottom":
                        if (before.CropBottom >= 0)
                            shape.PictureFormat.CropBottom =
                                (float)before.CropBottom;
                        break;
                    case "ChartHasTitle":
                    case "ChartTitle":
                    {
                        object chart = shape.Chart;
                        if (before.ChartHasTitle == 1)
                        {
                            ChartMemberSet(chart, "HasTitle", true);
                            ChartMemberSet(ChartMember(chart, "ChartTitle"),
                                "Text", before.ChartTitle ?? "");
                        }
                        else ChartMemberSet(chart, "HasTitle", false);
                        break;
                    }
                    case "ChartHasLegend":
                    case "ChartLegendPosition":
                    {
                        object chart = shape.Chart;
                        ChartMemberSet(chart, "HasLegend",
                            before.ChartHasLegend == 1);
                        if (before.ChartHasLegend == 1 &&
                            before.ChartLegendPosition != 0)
                            ChartMemberSet(ChartMember(chart, "Legend"),
                                "Position", before.ChartLegendPosition);
                        break;
                    }
                    case "ChartType":
                        if (before.ChartType != 0)
                            ChartMemberSet(shape.Chart, "ChartType",
                                before.ChartType);
                        break;
                    case "ChartDataLabels":
                    {
                        var series = ChartMember(shape.Chart,
                            "SeriesCollection") as Office.SeriesCollection;
                        if (series != null)
                            for (int i = 1; i <= series.Count; i++)
                                series.Item(i).HasDataLabels =
                                    before.ChartDataLabels == 1;
                        break;
                    }
                    case "HyperlinkAddress":
                    {
                        var action = shape.ActionSettings[
                            Ppt.PpMouseActivation.ppMouseClick];
                        string restoreAddress = null;
                        if (!string.IsNullOrEmpty(before.HyperlinkAddress))
                        {
                            // Never re-plant a file:/program hyperlink a
                            // tampered journal (or the pre-existing deck)
                            // carried; an unsafe address reverts to no link.
                            try { restoreAddress = OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(before.HyperlinkAddress); }
                            catch { restoreAddress = null; }
                        }
                        if (string.IsNullOrEmpty(restoreAddress))
                            action.Action = Ppt.PpActionType.ppActionNone;
                        else
                        {
                            action.Action =
                                Ppt.PpActionType.ppActionHyperlink;
                            action.Hyperlink.Address = restoreAddress;
                        }
                        break;
                    }
                }
            }
        }

        /// <summary>Undo journal revert for PowerPoint: restore notes/shape
        /// text (only if the after-text is still exactly in place, so a
        /// later user edit is never overwritten), or delete the inserted
        /// slide (by stable SlideID; title match only for entries
        /// journalled before SlideID capture, ambiguous matches fail
        /// honestly).</summary>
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
                if (!entry.MatchesDocument(pres.FullName))
                {
                    error = "This change was made in a different presentation; open that presentation to revert it.";
                    return false;
                }
                try { _app.StartNewUndoEntry(); } catch { }
                switch (snapshot.Kind)
                {
                    case JournalRevertKind.PowerPointNotesText:
                    {
                        var slide = ResolveSnapshotSlide(snapshot);
                        var shape = slide != null ? GetNotesBodyShape(slide) : null;
                        if (shape == null || shape.TextFrame == null)
                        {
                            error = "Speaker-notes placeholder is unavailable on slide " + snapshot.SlideIndex + ".";
                            return false;
                        }
                        if (snapshot.AfterText != null &&
                            !PowerPointFidelity.SameText(
                                shape.TextFrame.TextRange.Text,
                                snapshot.AfterText))
                        {
                            error = "The speaker notes have changed since OMNIX applied them; not reverting.";
                            return false;
                        }
                        shape.TextFrame.TextRange.Text = snapshot.BeforeText ?? "";
                        if (!PowerPointFidelity.SameText(
                                shape.TextFrame.TextRange.Text,
                                snapshot.BeforeText ?? ""))
                        {
                            error = "Journal revert read-back verification failed; inspect the notes before retrying.";
                            return false;
                        }
                        return true;
                    }
                    case JournalRevertKind.PowerPointShapeText:
                    {
                        var slide = ResolveSnapshotSlide(snapshot);
                        var shape = ResolveSnapshotShape(slide, snapshot);
                        if (shape == null)
                        {
                            error = "Shape \"" + snapshot.ShapeName + "\" no longer exists on slide " + snapshot.SlideIndex + ".";
                            return false;
                        }
                        var range = snapshot.TableRow > 0 && snapshot.TableColumn > 0
                            ? shape.Table.Cell(snapshot.TableRow, snapshot.TableColumn)
                                .Shape.TextFrame.TextRange
                            : shape.TextFrame.TextRange;
                        if (snapshot.AfterText != null &&
                            !PowerPointFidelity.SameText(range.Text,
                                snapshot.AfterText))
                        {
                            error = "The shape text has changed since OMNIX applied it; not reverting.";
                            return false;
                        }
                        range.Text = snapshot.BeforeText ?? "";
                        if (!PowerPointFidelity.SameText(range.Text,
                                snapshot.BeforeText ?? ""))
                        {
                            error = "Journal revert read-back verification failed; inspect the shape before retrying.";
                            return false;
                        }
                        return true;
                    }
                    case JournalRevertKind.PowerPointNewSlide:
                    {
                        Ppt.Slide match = null;
                        int matches = 0;
                        foreach (Ppt.Slide slide in pres.Slides)
                        {
                            bool hit = snapshot.SlideId != 0
                                ? SafeSlideId(slide) == snapshot.SlideId
                                : string.Equals(GetSlideTitle(slide), snapshot.AfterText,
                                    StringComparison.Ordinal);
                            if (hit)
                            {
                                match = slide;
                                matches++;
                            }
                        }
                        if (matches != 1)
                        {
                            error = matches == 0
                                ? "The inserted slide was not found (it may already be deleted)."
                                : "Several slides share that title; delete the inserted one manually.";
                            return false;
                        }
                        int deletedId = SafeSlideId(match);
                        match.Delete();
                        if (deletedId != 0)
                            foreach (Ppt.Slide slide in pres.Slides)
                                if (SafeSlideId(slide) == deletedId)
                                {
                                    error = "Journal revert read-back verification failed; the inserted slide is still present.";
                                    return false;
                                }
                        return true;
                    }
                    case JournalRevertKind.PowerPointShapeState:
                    {
                        var slide = ResolveSnapshotSlide(snapshot);
                        var shape = ResolveSnapshotShape(slide, snapshot);
                        if (shape == null)
                        {
                            error = "Shape \"" + snapshot.ShapeName + "\" no longer exists on slide " + snapshot.SlideIndex + ".";
                            return false;
                        }
                        Ppt.Shape target = shape;
                        if (snapshot.TableRow > 0 && snapshot.TableColumn > 0)
                        {
                            try
                            {
                                target = shape.Table.Cell(snapshot.TableRow,
                                    snapshot.TableColumn).Shape;
                            }
                            catch
                            {
                                error = "Table cell R" + snapshot.TableRow +
                                    "C" + snapshot.TableColumn +
                                    " no longer exists.";
                                return false;
                            }
                        }
                        var live = CaptureShapeState(target);
                        if (!PowerPointFidelity.GuardMatchesShape(live,
                                snapshot.ShapeBefore, snapshot.ShapeAfter,
                                snapshot.ChangedFields, snapshot.CapabilityId))
                        {
                            error = "The shape has changed since OMNIX applied this change; not reverting.";
                            return false;
                        }
                        string restoreError = ValidateRestoreShapeFields(
                            snapshot.ShapeBefore, snapshot.ChangedFields);
                        if (restoreError != null)
                        {
                            error = restoreError;
                            return false;
                        }
                        RestoreShapeFields(target, snapshot.ShapeBefore,
                            snapshot.ChangedFields);
                        // Read back the restored fields (hyperlink
                        // excluded: an unsafe before-address is
                        // deliberately reverted to no link).
                        var restored = CaptureShapeState(target);
                        foreach (string field in snapshot.ChangedFields)
                        {
                            if (field == "HyperlinkAddress") continue;
                            if (field == "ChartLegendPosition" &&
                                snapshot.ShapeBefore.ChartHasLegend == 0)
                                continue;
                            if (!PowerPointFidelity.ShapeFieldEquals(
                                    restored, snapshot.ShapeBefore, field))
                            {
                                error = "Journal revert read-back verification failed for " +
                                    field + "; inspect the shape before retrying.";
                                return false;
                            }
                        }
                        return true;
                    }
                    case JournalRevertKind.PowerPointTableState:
                    {
                        var slide = ResolveSnapshotSlide(snapshot);
                        var shape = ResolveSnapshotShape(slide, snapshot);
                        if (shape == null ||
                            shape.HasTable != Office.MsoTriState.msoTrue)
                        {
                            error = "Table \"" + snapshot.ShapeName + "\" no longer exists on slide " + snapshot.SlideIndex + ".";
                            return false;
                        }
                        var live = CaptureTableState(shape);
                        if (!PowerPointFidelity.GuardMatchesTable(live,
                                snapshot.TableAfter))
                        {
                            error = "The table has changed since OMNIX applied this change; not reverting.";
                            return false;
                        }
                        var before = snapshot.TableBefore;
                        // Fail closed before mutating on a corrupt/
                        // partial before-state (missing cell texts
                        // would otherwise be restored as blanks).
                        if (before == null || before.Rows < 1 ||
                            before.Columns < 1 || before.CellTexts == null ||
                            before.CellTexts.Count !=
                                before.Rows * before.Columns ||
                            (before.RowHeights != null &&
                             before.RowHeights.Count != before.Rows) ||
                            (before.ColumnWidths != null &&
                             before.ColumnWidths.Count != before.Columns))
                        {
                            error = "The table before-state was not captured completely; not reverting.";
                            return false;
                        }
                        var table = shape.Table;
                        var restorePlan = PowerPointFidelity
                            .TableRestorePlan(snapshot.CapabilityId);
                        // Fail closed BEFORE mutating on an owned
                        // before-value that was never captured: this
                        // check used to run after dimensions were
                        // already restored, leaving a half-revert.
                        var after = snapshot.TableAfter;
                        bool unknownBefore = false;
                        if (restorePlan.RestoreBanding &&
                            (before.HorzBanding < 0 ||
                             before.VertBanding < 0 ||
                             before.FirstRow < 0 || before.LastRow < 0 ||
                             before.FirstColumn < 0 ||
                             before.LastColumn < 0))
                            unknownBefore = true;
                        if (after != null)
                        {
                            if (restorePlan.RestoreHeights &&
                                before.RowHeights != null &&
                                after.RowHeights != null &&
                                before.RowHeights.Count ==
                                    after.RowHeights.Count)
                                for (int i = 0;
                                     i < before.RowHeights.Count; i++)
                                    if (before.RowHeights[i] <= 0 &&
                                        after.RowHeights[i] > 0)
                                        unknownBefore = true;
                            if (restorePlan.RestoreWidths &&
                                before.ColumnWidths != null &&
                                after.ColumnWidths != null &&
                                before.ColumnWidths.Count ==
                                    after.ColumnWidths.Count)
                                for (int i = 0;
                                     i < before.ColumnWidths.Count; i++)
                                    if (before.ColumnWidths[i] <= 0 &&
                                        after.ColumnWidths[i] > 0)
                                        unknownBefore = true;
                        }
                        if (unknownBefore)
                        {
                            error = "The table before-state was not captured completely; not reverting.";
                            return false;
                        }
                        // Restore dimensions first: a deleted row/column
                        // goes back at its original position, an added
                        // one (appended at the end) is removed there.
                        while (table.Rows.Count < before.Rows)
                        {
                            if (snapshot.TableRow >= 1 &&
                                snapshot.TableRow <= table.Rows.Count)
                                table.Rows.Add(snapshot.TableRow);
                            else table.Rows.Add();
                        }
                        while (table.Rows.Count > before.Rows)
                            table.Rows[table.Rows.Count].Delete();
                        while (table.Columns.Count < before.Columns)
                        {
                            if (snapshot.TableColumn >= 1 &&
                                snapshot.TableColumn <= table.Columns.Count)
                                table.Columns.Add(snapshot.TableColumn);
                            else table.Columns.Add();
                        }
                        while (table.Columns.Count > before.Columns)
                            table.Columns[table.Columns.Count].Delete();
                        // Capability-scoped size restore (TableRestorePlan):
                        // banding/add-row reverts must not reset size
                        // edits made after apply; row_height restores
                        // only its row, delete_row only the re-added
                        // row's height. Column widths first (narrower
                        // columns rewrap text taller), texts, heights
                        // last (layout re-grows earlier heights).
                        string sizeFailure = null;
                        // Restore column widths
                        if (restorePlan.RestoreWidths &&
                            before.ColumnWidths != null)
                            for (int c = 1; c <= before.Columns &&
                                 c - 1 < before.ColumnWidths.Count; c++)
                            {
                                if (snapshot.TableColumn >= 1 &&
                                    c != snapshot.TableColumn) continue;
                                if (before.ColumnWidths[c - 1] > 0)
                                {
                                    try
                                    {
                                        table.Columns[c].Width =
                                            (float)before.ColumnWidths[c - 1];
                                    }
                                    catch (Exception ex)
                                    {
                                        sizeFailure = "column " + c +
                                            " width: " + ex.Message;
                                    }
                                }
                            }
                        // Restore cell texts
                        for (int r = 1; r <= before.Rows; r++)
                            for (int c = 1; c <= before.Columns; c++)
                            {
                                int index = (r - 1) * before.Columns + (c - 1);
                                string text = index < before.CellTexts.Count
                                    ? before.CellTexts[index] ?? "" : "";
                                // Only rewrite cells whose text actually
                                // differs: banding/size reverts must not
                                // flatten mixed runs/hyperlinks in cells
                                // the change never touched.
                                var cellRange = table.Cell(r, c).Shape
                                    .TextFrame.TextRange;
                                if (!string.Equals(cellRange.Text ?? "",
                                        text, StringComparison.Ordinal))
                                    cellRange.Text = text;
                            }
                        // Restore row heights last
                        if (restorePlan.RestoreHeights &&
                            before.RowHeights != null)
                            for (int r = 1; r <= before.Rows &&
                                 r - 1 < before.RowHeights.Count; r++)
                            {
                                if (snapshot.TableRow >= 1 &&
                                    r != snapshot.TableRow) continue;
                                if (before.RowHeights[r - 1] > 0)
                                {
                                    try
                                    {
                                        table.Rows[r].Height =
                                            (float)before.RowHeights[r - 1];
                                    }
                                    catch (Exception ex)
                                    {
                                        sizeFailure = "row " + r +
                                            " height: " + ex.Message;
                                    }
                                }
                            }
                        if (restorePlan.RestoreBanding)
                        {
                            try
                            {
                                table.HorizBanding =
                                    before.HorzBanding == 1;
                                table.VertBanding =
                                    before.VertBanding == 1;
                                table.FirstRow = before.FirstRow == 1;
                                table.LastRow = before.LastRow == 1;
                                table.FirstCol =
                                    before.FirstColumn == 1;
                                table.LastCol =
                                    before.LastColumn == 1;
                            }
                            catch (Exception ex)
                            {
                                sizeFailure = "banding: " + ex.Message;
                            }
                        }
                        if (sizeFailure != null)
                        {
                            error = "Journal revert partially reverted: size restore failed (" +
                                sizeFailure +
                                "); inspect the table before retrying.";
                            return false;
                        }
                        // Exact read-back of owned fields, not guard
                        // semantics: heights-as-minimums verified a
                        // row still at 40 against before=10.
                        var restoredTable = CaptureTableState(shape);
                        if (!PowerPointFidelity.VerifyRestoredTable(
                                restoredTable, before,
                                snapshot.CapabilityId,
                                snapshot.TableRow, snapshot.TableColumn))
                        {
                            error = "Journal revert partially reverted: read-back verification failed; inspect the table before retrying.";
                            return false;
                        }
                        return true;
                    }
                    case JournalRevertKind.PowerPointSlideState:
                    {
                        var before = snapshot.SlideBefore;
                        if (snapshot.CapabilityId == "presentation.size")
                        {
                            var liveSize = CaptureSlideState(null);
                            if (!PowerPointFidelity.GuardMatchesSlide(
                                    liveSize, snapshot.SlideAfter,
                                    snapshot.ChangedFields))
                            {
                                error = "The slide size has changed since OMNIX applied it; not reverting.";
                                return false;
                            }
                            string sizeError =
                                ValidateRestoreSlideFields(before,
                                    snapshot.ChangedFields);
                            if (sizeError != null)
                            {
                                error = sizeError;
                                return false;
                            }
                            try
                            {
                                var setup = pres.PageSetup;
                                OMNIX.Core.Logging.PageSetupGuard
                                    .Execute("change_journal_revert",
                                        "undo", "presentation",
                                        "unknown",
                                        "presentation.size", true, new[]
                                        {
                                            new OMNIX.Core.Logging
                                                .PageSetupSpec(
                                                "SlideWidth",
                                                OMNIX.Core.Logging
                                                    .PageSetupValue.Double,
                                                (float)before.SlideWidth,
                                                () => setup.SlideWidth,
                                                v => setup.SlideWidth =
                                                    Convert.ToSingle(v)),
                                            new OMNIX.Core.Logging
                                                .PageSetupSpec(
                                                "SlideHeight",
                                                OMNIX.Core.Logging
                                                    .PageSetupValue.Double,
                                                (float)before.SlideHeight,
                                                () => setup.SlideHeight,
                                                v => setup.SlideHeight =
                                                    Convert.ToSingle(v))
                                        });
                            }
                            catch { return false; }
                            if (Math.Abs(pres.PageSetup.SlideWidth -
                                        before.SlideWidth) > 0.5 ||
                                Math.Abs(pres.PageSetup.SlideHeight -
                                        before.SlideHeight) > 0.5)
                            {
                                error = "Journal revert read-back verification failed; inspect the slide size before retrying.";
                                return false;
                            }
                            return true;
                        }
                        var slide = ResolveSnapshotSlide(snapshot);
                        if (slide == null)
                        {
                            error = "Slide " + snapshot.SlideIndex + " no longer exists.";
                            return false;
                        }
                        var live = CaptureSlideState(slide);
                        if (!PowerPointFidelity.GuardMatchesSlide(live,
                                snapshot.SlideAfter, snapshot.ChangedFields))
                        {
                            error = "The slide has changed since OMNIX applied this change; not reverting.";
                            return false;
                        }
                        string slideRestoreError =
                            ValidateRestoreSlideFields(before,
                                snapshot.ChangedFields);
                        if (slideRestoreError != null)
                        {
                            error = slideRestoreError;
                            return false;
                        }
                        foreach (string field in snapshot.ChangedFields)
                        {
                            switch (field)
                            {
                                case "LayoutName":
                                case "LayoutIndex":
                                {
                                    var layouts = slide.Master.CustomLayouts;
                                    Ppt.CustomLayout layout = null;
                                    if (before.LayoutIndex >= 1 &&
                                        before.LayoutIndex <= layouts.Count &&
                                        string.Equals(
                                            layouts[before.LayoutIndex].Name,
                                            before.LayoutName,
                                            StringComparison.Ordinal))
                                        layout = layouts[before.LayoutIndex];
                                    else
                                    {
                                        int matches = 0;
                                        for (int i = 1; i <= layouts.Count; i++)
                                            if (string.Equals(layouts[i].Name,
                                                    before.LayoutName,
                                                    StringComparison.Ordinal))
                                            { layout = layouts[i]; matches++; }
                                        if (matches != 1) layout = null;
                                    }
                                    if (layout == null)
                                    {
                                        error = "Layout \"" + before.LayoutName + "\" no longer exists in this slide master.";
                                        return false;
                                    }
                                    slide.CustomLayout = layout;
                                    break;
                                }
                                case "FollowMasterBackground":
                                    slide.FollowMasterBackground =
                                        TriStateOf(before.FollowMasterBackground);
                                    break;
                                case "BackgroundFillType":
                                case "BackgroundColorOle":
                                    if (before.FollowMasterBackground == 1)
                                        slide.FollowMasterBackground =
                                            Office.MsoTriState.msoTrue;
                                    else if (before.BackgroundFillType ==
                                            (int)Office.MsoFillType.msoFillBackground)
                                    {
                                        slide.FollowMasterBackground =
                                            Office.MsoTriState.msoFalse;
                                        slide.Background.Fill.Background();
                                    }
                                    else if (!string.IsNullOrEmpty(
                                            before.BackgroundColorOle))
                                    {
                                        slide.FollowMasterBackground =
                                            Office.MsoTriState.msoFalse;
                                        slide.Background.Fill.ForeColor.RGB =
                                            int.Parse(before.BackgroundColorOle);
                                        slide.Background.Fill.Solid();
                                    }
                                    break;
                                case "Hidden":
                                    slide.SlideShowTransition.Hidden =
                                        TriStateOf(before.Hidden);
                                    break;
                                case "FollowMasterGraphics":
                                    slide.DisplayMasterShapes =
                                        TriStateOf(
                                            before.FollowMasterGraphics);
                                    break;
                                case "FooterVisible":
                                case "FooterText":
                                    slide.HeadersFooters.Footer.Text =
                                        before.FooterText ?? "";
                                    slide.HeadersFooters.Footer.Visible =
                                        TriStateOf(before.FooterVisible);
                                    break;
                                case "SlideNumberVisible":
                                    slide.HeadersFooters.SlideNumber
                                        .Visible = TriStateOf(
                                            before.SlideNumberVisible);
                                    break;
                                case "NotesAlignment":
                                case "NotesTextDirection":
                                {
                                    var notes =
                                        CapabilityArgs.NotesBodyShape(slide);
                                    if (notes == null)
                                    {
                                        error = "Speaker-notes placeholder is unavailable on slide " + snapshot.SlideIndex + ".";
                                        return false;
                                    }
                                    notes.TextFrame.TextRange
                                        .ParagraphFormat.Alignment =
                                        (Ppt.PpParagraphAlignment)
                                            before.NotesAlignment;
                                    try
                                    {
                                        notes.TextFrame2.TextRange
                                            .ParagraphFormat.TextDirection =
                                            before.NotesTextDirection == 1
                                                ? Office.MsoTextDirection
                                                    .msoTextDirectionRightToLeft
                                                : Office.MsoTextDirection
                                                    .msoTextDirectionLeftToRight;
                                    }
                                    catch { }
                                    break;
                                }
                            }
                        }
                        // Read back restored fields (background fill/
                        // colour excluded when following the master:
                        // the master owns those values then).
                        var verifyFields = new List<string>();
                        foreach (string field in snapshot.ChangedFields)
                        {
                            if (before.FollowMasterBackground == 1 &&
                                (field == "BackgroundFillType" ||
                                 field == "BackgroundColorOle"))
                                continue;
                            verifyFields.Add(field);
                        }
                        if (verifyFields.Count > 0 &&
                            !PowerPointFidelity.GuardMatchesSlide(
                                CaptureSlideState(slide), before,
                                verifyFields))
                        {
                            error = "Journal revert read-back verification failed; inspect the slide before retrying.";
                            return false;
                        }
                        return true;
                    }
                    case JournalRevertKind.PowerPointCreatedShape:
                    {
                        if (snapshot.ShapeId == 0)
                        {
                            error = "The created shape was not identified; delete it manually.";
                            return false;
                        }
                        var slide = ResolveSnapshotSlide(snapshot);
                        var shape = ResolveSnapshotShape(slide, snapshot);
                        if (shape == null)
                        {
                            error = "The created shape was not found (it may already be deleted).";
                            return false;
                        }
                        shape.Delete();
                        if (ResolveSnapshotShape(slide, snapshot) != null)
                        {
                            error = "Journal revert read-back verification failed; the created shape is still present.";
                            return false;
                        }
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
            // Capture and clear the pending snapshots BEFORE applying:
            // a failed or cancelled preview must never leave a stale
            // snapshot that a later, unrelated apply stamps with its
            // slide/shape id (Reject would then delete that later
            // slide/shape). Only the exact previewed arguments stamp.
            var newSlideSnapshot = string.Equals(_pendingNewSlideArgs,
                    argumentsJson, StringComparison.Ordinal)
                ? _pendingNewSlideSnapshot : null;
            var createdShapeSnapshot = string.Equals(
                    _pendingCreatedShapeArgs, argumentsJson,
                    StringComparison.Ordinal)
                ? _pendingCreatedShapeSnapshot : null;
            _pendingNewSlideSnapshot = null;
            _pendingNewSlideArgs = null;
            _pendingCreatedShapeSnapshot = null;
            _pendingCreatedShapeArgs = null;
            var alignSnapshot = string.Equals(_pendingAlignArgs,
                    argumentsJson, StringComparison.Ordinal)
                ? _pendingAlignSnapshot : null;
            _pendingAlignSnapshot = null;
            _pendingAlignArgs = null;
            try { _app.StartNewUndoEntry(); } catch { }
            PowerPointCapabilityEngine.Apply(_app, argumentsJson);
            // Stamp the inserted slide's stable id into the previewed
            // journal snapshot (slide.add only; see field comment).
            try
            {
                if (newSlideSnapshot != null)
                {
                    var slide = GetSlide(newSlideSnapshot.SlideIndex);
                    if (slide != null)
                    {
                        newSlideSnapshot.SlideId = SafeSlideId(slide);
                        newSlideSnapshot.SlideIndex = slide.SlideIndex;
                    }
                }
            }
            catch { }
            // Stamp the created shape's stable id the same way: exactly
            // one new id on the target slide, or Reject stays disabled.
            try
            {
                if (createdShapeSnapshot != null)
                {
                    var slide = ResolveSnapshotSlide(
                        createdShapeSnapshot);
                    if (slide != null)
                    {
                        var afterIds = new List<int>();
                        foreach (Ppt.Shape shape in slide.Shapes)
                            afterIds.Add(SafeShapeId(shape));
                        int createdId = PowerPointFidelity.CreatedShapeId(
                            createdShapeSnapshot.ExistingShapeIds,
                            afterIds);
                        if (createdId != 0)
                        {
                            createdShapeSnapshot.ShapeId = createdId;
                            foreach (Ppt.Shape shape in slide.Shapes)
                                if (SafeShapeId(shape) == createdId)
                                    createdShapeSnapshot.ShapeName =
                                        shape.Name;
                        }
                        else createdShapeSnapshot.Truncated = true;
                    }
                    else createdShapeSnapshot.Truncated = true;
                }
            }
            catch
            {
                if (createdShapeSnapshot != null)
                    createdShapeSnapshot.Truncated = true;
            }
            // Stamp align/zorder exact landing state; without the
            // stamp the guard would compare against the before-copy
            // and refuse every real landing, so failure truncates.
            try
            {
                if (alignSnapshot != null)
                {
                    var slide = ResolveSnapshotSlide(alignSnapshot);
                    var shape = slide == null ? null
                        : ResolveSnapshotShape(slide, alignSnapshot);
                    if (shape != null)
                        alignSnapshot.ShapeAfter = CaptureShapeState(shape);
                    else alignSnapshot.Truncated = true;
                }
            }
            catch
            {
                if (alignSnapshot != null)
                    alignSnapshot.Truncated = true;
            }
        }

        public WritePreview PrepareWrite(string toolName, string argumentsJson)
        {
            if (toolName == ToolNames.ExecuteOfficeCapability) return PrepareCapability(argumentsJson);
            var args = ToolArguments.Parse(argumentsJson);
            switch (toolName)
            {
                case ToolNames.InsertSlide:
                {
                    string title = RequireTextArg(args, "title", MaxSlideTitleChars, "slide title", toolName);
                    string body = RequireTextArg(args, "body", MaxSlideBodyChars, "slide body", toolName);
                    int requested = InsertIndexArg(args);
                    int resolved = NormalizeInsertIndex(requested);
                    // Always snapshot (even an empty-title slide is
                    // revertible once Apply stamps its SlideID).
                    var snapshot = new JournalSnapshot
                    {
                        Kind = JournalRevertKind.PowerPointNewSlide,
                        SlideIndex = resolved,
                        AfterText = title
                    };
                    _pendingNewSlideSnapshot = snapshot;
                    _pendingNewSlideArgs = argumentsJson;
                    int slideCount = ActiveSlideCount();
                    return new WritePreview
                    {
                        ToolName = toolName,
                        Title = "PowerPoint — insert slide",
                        TitleFa = "PowerPoint — درج اسلاید",
                        SummaryEn = "Insert a new slide at position " + resolved,
                        SummaryFa = "درج اسلاید جدید در موقعیت " +
                            Localization.BidiText.LocalizeDigits(resolved.ToString(), true),
                        DetailsEn = "Before: presentation currently has " + slideCount +
                            " slides.\nAfter — exact changes: a new slide at position " +
                            resolved + " with title: " +
                            TextUtil.Truncate(string.IsNullOrEmpty(title) ? "(empty)" : title, 500),
                        DetailsFa = "قبل: ارائه اکنون " +
                            Localization.BidiText.LocalizeDigits(slideCount.ToString(), true) +
                            " اسلاید دارد.\nبعد — تغییرات دقیق: اسلاید جدید در موقعیت " +
                            Localization.BidiText.LocalizeDigits(resolved.ToString(), true) +
                            " با عنوان: " +
                            TextUtil.Truncate(string.IsNullOrEmpty(title) ? "(خالی)" : title, 500),
                        Before = "Presentation currently has " + slideCount + " slides.",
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
                        JournalSnapshot = snapshot
                    };
                }
                case ToolNames.AddSpeakerNotes:
                {
                    int idx = ParseInt(args.Get("slide", "0"), 0);
                    Ppt.Slide slide = GetSlide(idx);
                    if (slide == null)
                        throw new OmnixException(ErrorCode.CORE_ERROR, "Cannot resolve target slide.", toolName, "Open or select the target slide.");
                    string notes = RequireTextArg(args, "notes", MaxSpeakerNotesChars, "speaker notes", toolName);
                    _pendingNotesArgs = argumentsJson;
                    _pendingNotesSlideId = SafeSlideId(slide);
                    string before = GetNotes(slide, PreviewChars);
                    return new WritePreview
                    {
                        ToolName = toolName,
                        Title = "PowerPoint — add speaker notes",
                        TitleFa = "PowerPoint — افزودن یادداشت سخنران",
                        SummaryEn = "Add speaker notes to slide " + slide.SlideIndex,
                        SummaryFa = "افزودن یادداشت سخنران به اسلاید " +
                            Localization.BidiText.LocalizeDigits(slide.SlideIndex.ToString(), true),
                        DetailsEn = "Before: current notes of slide " + slide.SlideIndex +
                            ": " + TextUtil.Truncate(before, PreviewChars) +
                            "\nAfter — exact changes: new notes characters: " + notes.Length +
                            Environment.NewLine + TextUtil.Truncate(notes, PreviewChars),
                        DetailsFa = "قبل: یادداشت‌های کنونی اسلاید " +
                            Localization.BidiText.LocalizeDigits(slide.SlideIndex.ToString(), true) +
                            ": " + TextUtil.Truncate(before, PreviewChars) +
                            "\nبعد — تغییرات دقیق: نویسه‌های یادداشت جدید: " +
                            Localization.BidiText.LocalizeDigits(notes.Length.ToString(), true) +
                            Environment.NewLine + TextUtil.Truncate(notes, PreviewChars),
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
                        JournalSnapshot = NotesSnapshot(slide, notes)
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
                    string title = RequireTextArg(args, "title", MaxSlideTitleChars, "slide title", toolName);
                    string body = RequireTextArg(args, "body", MaxSlideBodyChars, "slide body", toolName);
                    int requested = InsertIndexArg(args);
                    int index = NormalizeInsertIndex(requested);
                    var slide = PowerPointMasterCom.AddSlide(pres, index,
                        !string.IsNullOrEmpty(title),
                        !string.IsNullOrEmpty(body),
                        Ppt.PpSlideLayout.ppLayoutText);
                    // Stamp the stable id immediately: if a later COM
                    // call in this apply fails, the partial journal
                    // entry can still delete exactly this slide. Only
                    // the exact previewed arguments stamp; a stale
                    // pending snapshot is cleared, never stamped.
                    if (_pendingNewSlideSnapshot != null &&
                        string.Equals(_pendingNewSlideArgs, argumentsJson,
                            StringComparison.Ordinal))
                    {
                        _pendingNewSlideSnapshot.SlideId = SafeSlideId(slide);
                        _pendingNewSlideSnapshot.SlideIndex = slide.SlideIndex;
                    }
                    _pendingNewSlideSnapshot = null;
                    _pendingNewSlideArgs = null;
                    Ppt.Shape titleShape, bodyShape;
                    PowerPointMasterCom.FindTitleBody(slide,
                        out titleShape, out bodyShape);
                    // A missing placeholder must fail honestly (partial
                    // apply, journalled) instead of silently creating
                    // an empty slide and claiming success.
                    if (!string.IsNullOrEmpty(title) && titleShape == null)
                        throw new InvalidOperationException(
                            "The new slide has no title placeholder in this theme; the slide was created empty. Reject it in the journal or delete it, then inspect the layout.");
                    if (!string.IsNullOrEmpty(body) && bodyShape == null)
                        throw new InvalidOperationException(
                            "The new slide has no body placeholder in this theme; the slide was created without its body. Reject it in the journal or delete it, then inspect the layout.");
                    if (!string.IsNullOrEmpty(title))
                    {
                        titleShape.TextFrame.TextRange.Text = title;
                        PowerPointMasterCom.ApplyTextDesign(slide, titleShape, title, true);
                    }
                    if (!string.IsNullOrEmpty(body))
                    {
                        bodyShape.TextFrame.TextRange.Text = body;
                        PowerPointMasterCom.ApplyTextDesign(slide, bodyShape, body, false);
                    }
                    // Read back exact text (line endings normalized).
                    if (!string.IsNullOrEmpty(title) &&
                        !string.Equals(Agent.OfficePostconditions.NormalizeLineEndings(
                            titleShape.TextFrame.TextRange.Text),
                            Agent.OfficePostconditions.NormalizeLineEndings(title),
                            StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Slide title read-back verification failed; inspect the new slide before retrying.");
                    if (!string.IsNullOrEmpty(body) &&
                        !string.Equals(Agent.OfficePostconditions.NormalizeLineEndings(
                            bodyShape.TextFrame.TextRange.Text),
                            Agent.OfficePostconditions.NormalizeLineEndings(body),
                            StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Slide body read-back verification failed; inspect the new slide before retrying.");
                    // Design accent bar along the top edge, default
                    // theme only: a themed master owns its decoration
                    // and an extra bar would fight it (and pollute the
                    // shape list the journal/postconditions read).
                    try
                    {
                        if (PowerPointFidelity.ApplyDesignSystem(
                                PowerPointMasterCom.DesignName(slide)))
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
                    // Identity guard for the previewed target: slides
                    // inserted/deleted while confirmation was open make
                    // the index name a different slide.
                    bool pendingMatches = string.Equals(_pendingNotesArgs,
                        argumentsJson, StringComparison.Ordinal);
                    int pendingSlideId = _pendingNotesSlideId;
                    _pendingNotesArgs = null;
                    _pendingNotesSlideId = 0;
                    if (pendingMatches && pendingSlideId != 0 &&
                        SafeSlideId(slide) != pendingSlideId)
                        throw new OmnixException(ErrorCode.CORE_ERROR,
                            "The target slide changed after the preview was approved; nothing was written.",
                            toolName, "Re-preview the notes for the intended slide.");
                    string notes = RequireTextArg(args, "notes", MaxSpeakerNotesChars, "speaker notes", toolName);
                    var noteShape = GetNotesBodyShape(slide);
                    if (noteShape == null || noteShape.TextFrame == null)
                        throw new OmnixException(ErrorCode.CORE_ERROR,
                            "Speaker-notes placeholder is unavailable on this slide.", toolName,
                            "Use a presentation/slide layout with a standard notes body placeholder.");
                    noteShape.TextFrame.TextRange.Text = notes;
                    if (!PowerPointFidelity.SameText(
                            noteShape.TextFrame.TextRange.Text, notes))
                        throw new InvalidOperationException(
                            "Speaker-notes read-back verification failed; inspect the notes before retrying.");
                    break;
                }
                default:
                    throw new OmnixException(ErrorCode.CORE_ERROR, "Unknown PowerPoint write tool: " + toolName, "", "");
            }
            Logging.Logger.Install("PowerPoint write tool applied: " + toolName);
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
            // Persian/Arabic digits ("۲") are how Dari requests name a
            // slide; plain int.TryParse failed and the caller silently
            // fell back (append / active slide).
            int v;
            return HostGuards.TryParseIntArg(s, out v) ? v : fallback;
        }

        /// <summary>insert_slide index: absent/empty = append (0). An
        /// explicitly supplied but invalid index (unparsable, zero or
        /// negative) must refuse, never silently append at the end.</summary>
        private static int InsertIndexArg(ToolArguments args)
        {
            string raw = args.Get("index", "");
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            int v;
            if (!HostGuards.TryParseIntArg(raw.Trim(), out v) || v < 1)
                throw new ArgumentException(
                    "index must be a one-based slide position; " +
                    "omit it to append at the end. No slide was created.");
            return v;
        }

        /// <summary>Strict bounded plain-text argument: a JSON object/
        /// array/number must not be stringified into slide text, and
        /// control/bidi-override characters are refused (see
        /// PowerPointFidelity.ValidatePlainText).</summary>
        private static string RequireTextArg(ToolArguments args, string key,
            int limit, string label, string toolName)
        {
            var token = args.Token(key);
            if (token != null &&
                token.Type != Newtonsoft.Json.Linq.JTokenType.Null &&
                token.Type != Newtonsoft.Json.Linq.JTokenType.String)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    "PowerPoint " + label + " must be a string.", toolName,
                    "Send " + key + " as a JSON string.");
            string value = token == null ||
                token.Type == Newtonsoft.Json.Linq.JTokenType.Null
                ? "" : (string)token;
            try { PowerPointFidelity.ValidatePlainText(value, label); }
            catch (ArgumentException ex)
            {
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    ex.Message, toolName,
                    "Remove invisible control characters and retry.");
            }
            return RequireBounded(value, limit, label, toolName);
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

        private static int SafeSlideId(Ppt.Slide slide)
        {
            try { return slide != null ? slide.SlideID : 0; } catch { return 0; }
        }

        private static int SafeShapeId(Ppt.Shape shape)
        {
            try { return shape != null ? shape.Id : 0; } catch { return 0; }
        }

        /// <summary>Notes before-snapshot with honest truncation: the
        /// old capture read at most MaxSpeakerNotesChars and never
        /// flagged it, so Reject would restore truncated notes and
        /// silently lose the rest.</summary>
        private static JournalSnapshot NotesSnapshot(Ppt.Slide slide, string afterText)
        {
            int length = 0;
            try
            {
                var shape = GetNotesBodyShape(slide);
                if (shape != null && shape.TextFrame != null)
                    length = shape.TextFrame.TextRange.Length;
            }
            catch { }
            return new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointNotesText,
                SlideIndex = slide.SlideIndex,
                SlideId = SafeSlideId(slide),
                BeforeText = GetNotes(slide, MaxSpeakerNotesChars),
                AfterText = afterText,
                Truncated = length > MaxSpeakerNotesChars
            };
        }

        /// <summary>Resolve a snapshot's slide by stable SlideID first:
        /// SlideIndex alone reverts onto the wrong slide after any
        /// insert/delete before it.</summary>
        private Ppt.Slide ResolveSnapshotSlide(JournalSnapshot snapshot)
        {
            var pres = CapabilityArgs.ActivePresentation(_app);
            if (pres == null || snapshot == null) return null;
            if (snapshot.SlideId != 0)
            {
                foreach (Ppt.Slide slide in pres.Slides)
                    if (SafeSlideId(slide) == snapshot.SlideId) return slide;
                return null;
            }
            return GetSlide(snapshot.SlideIndex);
        }

        private static Ppt.Shape ResolveSnapshotShape(Ppt.Slide slide, JournalSnapshot snapshot)
        {
            if (slide == null || snapshot == null) return null;
            if (snapshot.ShapeId != 0)
            {
                foreach (Ppt.Shape shape in slide.Shapes)
                    if (SafeShapeId(shape) == snapshot.ShapeId) return shape;
                return null;
            }
            try { return slide.Shapes[snapshot.ShapeName]; } catch { return null; }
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
    /// <summary>
    /// COM side of slide-master fidelity, shared by the adapter and the
    /// capability engine. New slides are created from the neighbouring
    /// slide's master custom layout (Slides.AddSlide) so a multi-master
    /// deck keeps the right master/design; the built-in PpSlideLayout
    /// path (Slides.Add) is only the fallback for an empty presentation
    /// or a master with no layout that can hold the requested text.
    /// Direct design-system formatting is applied only on the default
    /// Office theme; a real theme/master keeps its own fonts, colours
    /// and table style (PowerPointFidelity.ApplyDesignSystem).
    /// </summary>
    internal static class PowerPointMasterCom
    {
        public static string DesignName(Ppt.Slide slide)
        {
            try { return slide != null ? slide.Design.Name : ""; }
            catch { return ""; }
        }

        public static Ppt.Slide AddSlide(Ppt.Presentation pres, int index,
            bool needTitle, bool needBody, Ppt.PpSlideLayout fallback)
        {
            try
            {
                Ppt.Slide neighbour = null;
                if (pres.Slides.Count > 0)
                {
                    int neighbourIndex = index > 1
                        ? Math.Min(index - 1, pres.Slides.Count) : 1;
                    neighbour = pres.Slides[neighbourIndex];
                }
                if (neighbour != null)
                {
                    var layouts = neighbour.Master.CustomLayouts;
                    var candidates =
                        new List<PowerPointFidelity.LayoutCandidate>();
                    for (int i = 1; i <= layouts.Count; i++)
                        candidates.Add(DescribeLayout(layouts[i], i));
                    int chosen = PowerPointFidelity.ChooseLayout(
                        candidates, needTitle, needBody);
                    if (chosen >= 1)
                        return pres.Slides.AddSlide(index, layouts[chosen]);
                }
            }
            catch { /* fall through to the built-in layout */ }
            return pres.Slides.Add(index, fallback);
        }

        private static PowerPointFidelity.LayoutCandidate DescribeLayout(
            Ppt.CustomLayout layout, int index)
        {
            var candidate = new PowerPointFidelity.LayoutCandidate
            {
                Index = index
            };
            try { candidate.Name = layout.Name; } catch { }
            try
            {
                foreach (Ppt.Shape placeholder in layout.Shapes.Placeholders)
                {
                    candidate.PlaceholderCount++;
                    try
                    {
                        var type = placeholder.PlaceholderFormat.Type;
                        switch (type)
                        {
                            case Ppt.PpPlaceholderType.ppPlaceholderTitle:
                            case Ppt.PpPlaceholderType.ppPlaceholderCenterTitle:
                            case Ppt.PpPlaceholderType.ppPlaceholderVerticalTitle:
                                candidate.HasTitle = true;
                                break;
                            case Ppt.PpPlaceholderType.ppPlaceholderBody:
                            case Ppt.PpPlaceholderType.ppPlaceholderVerticalBody:
                                candidate.HasBody = true;
                                break;
                            case Ppt.PpPlaceholderType.ppPlaceholderObject:
                            case Ppt.PpPlaceholderType.ppPlaceholderVerticalObject:
                                // Content placeholder: can hold body text
                                // unless it is already typed as chart/
                                // table/picture/media content.
                                candidate.HasBody = true;
                                try
                                {
                                    // ContainedType is MsoShapeType (the
                                    // contained shape), not PpPlaceholderType.
                                    var contained = placeholder
                                        .PlaceholderFormat.ContainedType;
                                    if (contained ==
                                            Office.MsoShapeType.msoChart ||
                                        contained ==
                                            Office.MsoShapeType.msoTable ||
                                        contained ==
                                            Office.MsoShapeType.msoPicture ||
                                        contained ==
                                            Office.MsoShapeType.msoLinkedPicture ||
                                        contained ==
                                            Office.MsoShapeType.msoMedia)
                                        candidate.HasNonTextPlaceholder = true;
                                }
                                catch { }
                                break;
                            case Ppt.PpPlaceholderType.ppPlaceholderChart:
                            case Ppt.PpPlaceholderType.ppPlaceholderTable:
                            case Ppt.PpPlaceholderType.ppPlaceholderPicture:
                            case Ppt.PpPlaceholderType.ppPlaceholderMediaClip:
                            case Ppt.PpPlaceholderType.ppPlaceholderBitmap:
                            case Ppt.PpPlaceholderType.ppPlaceholderOrgChart:
                                candidate.HasNonTextPlaceholder = true;
                                break;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return candidate;
        }

        /// <summary>Title/body placeholders by type, not position: a
        /// custom master can order them differently and title/body would
        /// swap. A content (object) placeholder is accepted as body when
        /// the layout has no body placeholder.</summary>
        public static void FindTitleBody(Ppt.Slide slide,
            out Ppt.Shape titleShape, out Ppt.Shape bodyShape)
        {
            titleShape = null;
            bodyShape = null;
            Ppt.Shape contentShape = null;
            try { titleShape = slide.Shapes.Title; } catch { }
            foreach (Ppt.Shape placeholder in slide.Shapes.Placeholders)
            {
                try
                {
                    var type = placeholder.PlaceholderFormat.Type;
                    if (titleShape == null &&
                        (type == Ppt.PpPlaceholderType.ppPlaceholderTitle ||
                         type == Ppt.PpPlaceholderType.ppPlaceholderCenterTitle ||
                         type == Ppt.PpPlaceholderType.ppPlaceholderVerticalTitle))
                        titleShape = placeholder;
                    else if (bodyShape == null &&
                        (type == Ppt.PpPlaceholderType.ppPlaceholderBody ||
                         type == Ppt.PpPlaceholderType.ppPlaceholderVerticalBody))
                        bodyShape = placeholder;
                    else if (contentShape == null &&
                        (type == Ppt.PpPlaceholderType.ppPlaceholderObject ||
                         type == Ppt.PpPlaceholderType.ppPlaceholderVerticalObject) &&
                        placeholder.HasTextFrame ==
                            Office.MsoTriState.msoTrue)
                        contentShape = placeholder;
                }
                catch { }
            }
            if (bodyShape == null) bodyShape = contentShape;
        }

        /// <summary>Design-system text formatting, master-faithful: on a
        /// themed deck the master/layout already defines font, size,
        /// weight and colour, so only script alignment is touched.</summary>
        public static void ApplyTextDesign(Ppt.Slide slide, Ppt.Shape shape,
            string text, bool title)
        {
            try
            {
                if (shape == null ||
                    shape.HasTextFrame != Office.MsoTriState.msoTrue) return;
                bool persian = Agent.Database.DesignSystem.IsPersianText(text);
                string design = DesignName(slide);
                var range = shape.TextFrame.TextRange;
                if (PowerPointFidelity.ApplyDesignSystem(design))
                {
                    var plan = Agent.Database.DesignSystem.Ppt.PlanFor(persian);
                    range.Font.Name = plan.FontName;
                    // Complex-script font: Persian runs render with
                    // NameComplexScript, so Font.Name alone left
                    // Dari text in the theme's complex-script font.
                    range.Font.NameComplexScript = plan.FontName;
                    range.Font.Size = title
                        ? plan.TitleFontSizePt : plan.BodyFontSizePt;
                    range.Font.Bold = title
                        ? Office.MsoTriState.msoTrue
                        : Office.MsoTriState.msoFalse;
                    range.Font.Color.RGB = Agent.Database.DesignSystem.OleColor(
                        title ? plan.TitleColorHex : plan.BodyColorHex);
                }
                if (PowerPointFidelity.ApplyScriptAlignment(design, persian))
                {
                    range.ParagraphFormat.Alignment = persian
                        ? Ppt.PpParagraphAlignment.ppAlignRight
                        : Ppt.PpParagraphAlignment.ppAlignLeft;
                    // Alignment alone leaves paragraph direction
                    // LTR: embedded numbers/Latin/punctuation in a
                    // new Persian slide ordered wrongly.
                    try
                    {
                        shape.TextFrame2.TextRange.ParagraphFormat
                            .TextDirection = persian
                            ? Office.MsoTextDirection
                                .msoTextDirectionRightToLeft
                            : Office.MsoTextDirection
                                .msoTextDirectionLeftToRight;
                    }
                    catch { }
                }
            }
            catch { /* design is cosmetic; text already written */ }
        }

        /// <summary>Per-cell script design: Persian cells align
        /// right with RTL paragraph direction (alignment alone
        /// orders embedded numbers/Latin wrongly), English cells
        /// left/LTR. Table design runs on the empty table, so
        /// table.cell_text re-runs this once real text lands.
        /// </summary>
        public static void ApplyCellTextDesign(
            Ppt.Shape cellShape, bool persian)
        {
            try
            {
                if (cellShape == null ||
                    cellShape.HasTextFrame !=
                        Office.MsoTriState.msoTrue) return;
                var range = cellShape.TextFrame.TextRange;
                range.ParagraphFormat.Alignment = persian
                    ? Ppt.PpParagraphAlignment.ppAlignRight
                    : Ppt.PpParagraphAlignment.ppAlignLeft;
                try
                {
                    cellShape.TextFrame2.TextRange.ParagraphFormat
                        .TextDirection = persian
                        ? Office.MsoTextDirection
                            .msoTextDirectionRightToLeft
                        : Office.MsoTextDirection
                            .msoTextDirectionLeftToRight;
                }
                catch { }
                if (persian)
                {
                    string font = Agent.Database.DesignSystem
                        .Ppt.PlanFor(true).FontName;
                    range.Font.Name = font;
                    range.Font.NameComplexScript = font;
                }
            }
            catch { /* design is cosmetic; text already written */ }
        }

        /// <summary>Table design, master-faithful: header/banding flags
        /// let the theme's table style do the work on a themed deck;
        /// cell painting happens only on the default theme.</summary>
        public static void ApplyTableDesign(Ppt.Slide slide, Ppt.Shape shape)
        {
            try
            {
                if (shape == null ||
                    shape.HasTable != Office.MsoTriState.msoTrue) return;
                var table = shape.Table;
                try { table.FirstRow = true; table.HorizBanding = true; }
                catch { }
                if (!PowerPointFidelity.ApplyDesignSystem(DesignName(slide)))
                    return;
                int headerFill = Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.Accent);
                int headerFont = Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.AccentInk);
                int bandFill = Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.BandFill);
                int ink = Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.Ink);
                int paper = Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.Paper);
                for (int r = 1; r <= Math.Min(table.Rows.Count, 75); r++)
                    for (int c = 1; c <= Math.Min(table.Columns.Count, 75); c++)
                    {
                        var cell = table.Cell(r, c);
                        cell.Shape.Fill.ForeColor.RGB =
                            r == 1 ? headerFill : (r % 2 == 0 ? bandFill : paper);
                        cell.Shape.Fill.Solid();
                        var range = cell.Shape.TextFrame.TextRange;
                        bool cellPersian = Agent.Database.DesignSystem
                            .IsPersianText(range.Text ?? "");
                        string cellFont = Agent.Database.DesignSystem
                            .Ppt.PlanFor(cellPersian).FontName;
                        range.Font.Name = cellFont;
                        range.Font.NameComplexScript = cellFont;
                        range.Font.Size =
                            Agent.Database.DesignSystem.Ppt.MinimumFontSize;
                        range.Font.Bold = r == 1
                            ? Office.MsoTriState.msoTrue
                            : Office.MsoTriState.msoFalse;
                        range.Font.Color.RGB = r == 1 ? headerFont : ink;
                        ApplyCellTextDesign(cell.Shape, cellPersian);
                    }
            }
            catch { /* design is cosmetic; the table itself already exists */ }
        }
    }

}
