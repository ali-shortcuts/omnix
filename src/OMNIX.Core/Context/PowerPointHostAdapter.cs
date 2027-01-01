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
        // Text-write snapshot whose rich after-format (Font2/
        // ParagraphFormat2) is stamped live post-apply (db0537d27).
        private JournalSnapshot _pendingTextSnapshot;
        private string _pendingTextArgs;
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
            // Lane B: PowerPoint reveals journaled nothing
            // (only Excel live_follow existed); the exact
            // slide/paragraph/shape target is now recorded.
            try
            {
                Logging.RuntimeDiagnosticJournal.Event(
                    "live_follow", toolName,
                    stage.ToString().ToLowerInvariant(),
                    null, null,
                    "outcome=attempted" +
                    Logging.RuntimeDiagnosticJournal
                        .RevealTargetDetailFromGetter(
                            key => args.Token(key)));
            }
            catch { }
            if (toolName == ToolNames.ExecuteOfficeCapability)
            {
                try
                {
                    // Execution lowercases the id; reveal must too.
                    string capability = args.Get("capability", "")
                        .Trim().ToLowerInvariant();
                    // Args may arrive as a stringified JSON object
                    // (weak models); Token-as-JObject read that as
                    // no target at all, so the slide never moved.
                    var nested = args.Token("args")
                        as Newtonsoft.Json.Linq.JObject;
                    if (nested == null)
                        nested = OMNIX.Core.AiGateway.Http
                            .ProviderProtocol.ParseObjectBounded(
                                args.Get("args", "{}"));
                    int slideIndex = 0;
                    if (nested != null && nested["slide"] != null)
                        HostGuards.TryParseIntArg(
                            nested["slide"].ToString(), out slideIndex);
                    else if (nested != null &&
                        capability == "slide.add" &&
                        nested["index"] != null)
                        // slide.add names its position "index", not
                        // "slide": the new slide was never shown.
                        HostGuards.TryParseIntArg(
                            nested["index"].ToString(), out slideIndex);
                    ActivateCapabilityRibbonTab(capability);
                    var pres = CapabilityArgs.ActivePresentation(_app);
                    if (slideIndex > 0 && _app.ActiveWindow != null &&
                        pres != null &&
                        slideIndex <= pres.Slides.Count)
                    {
                        _app.ActiveWindow.View.GotoSlide(slideIndex);
                        // Select the actual shape being worked on
                        // (index, name, or first of shapes[]), not
                        // just its slide: follow-along must land on
                        // the object, like Excel's cell selection.
                        SelectRevealShape(
                            pres.Slides[slideIndex], nested);
                    }
                }
                catch { }
                return;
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

        // Presentation only: select the capability's shape target
        // (shape = one-based index or exact name; shapes[] = first
        // entry) so the user sees the object being changed. Any
        // miss leaves the slide shown and never throws.
        private static void SelectRevealShape(Ppt.Slide slide,
            Newtonsoft.Json.Linq.JObject nested)
        {
            try
            {
                if (slide == null || nested == null) return;
                var token = nested["shape"];
                if (token == null)
                {
                    var many = nested["shapes"]
                        as Newtonsoft.Json.Linq.JArray;
                    if (many != null && many.Count > 0)
                        token = many[0];
                }
                if (token == null) return;
                int shapeIndex;
                if (HostGuards.TryParseIntArg(
                        token.ToString(), out shapeIndex))
                {
                    if (shapeIndex >= 1 &&
                        shapeIndex <= slide.Shapes.Count)
                        slide.Shapes[shapeIndex].Select(
                            Office.MsoTriState.msoFalse);
                    return;
                }
                string name = token.ToString().Trim();
                if (name.Length == 0) return;
                int limit = Math.Min(slide.Shapes.Count, 2000);
                for (int i = 1; i <= limit; i++)
                {
                    var shape = slide.Shapes[i];
                    if (string.Equals(shape.Name, name,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        shape.Select(Office.MsoTriState.msoFalse);
                        return;
                    }
                }
            }
            catch { }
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
                // Args wrapper required, exactly as the engine parses
                // it: flattened root args are NOT executed, so
                // snapshotting slide 3 while apply defaults to
                // slide 1 journalled the wrong target.
                var args = root["args"] as Newtonsoft.Json.Linq.JObject
                    ?? new Newtonsoft.Json.Linq.JObject();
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
                else if (slide != null && capability == "slide.duplicate")
                {
                    // CreatedSlide: the copy is a new slide; reuse
                    // the slide.add id-diff stamp so Reject deletes
                    // exactly the duplicate, never the original.
                    preview.JournalSnapshot = new JournalSnapshot
                    {
                        Kind = JournalRevertKind.PowerPointNewSlide,
                        CapabilityId = capability,
                        SlideIndex = slide.SlideIndex + 1
                    };
                    _pendingNewSlideSnapshot = preview.JournalSnapshot;
                    _pendingNewSlideArgs = argumentsJson;
                }
                else if (slide != null && capability == "slide.move")
                {
                    int to = PowerPointFidelity.ArgInt(args, "index", 1);
                    int count = ActiveSlideCount();
                    if (to < 1) to = 1;
                    if (count >= 1 && to > count) to = count;
                    preview.JournalSnapshot = new JournalSnapshot
                    {
                        Kind = JournalRevertKind.PowerPointSlideMove,
                        CapabilityId = capability,
                        SlideIndex = slide.SlideIndex,
                        SlideId = SafeSlideId(slide),
                        SlideMoveToIndex = to,
                        Truncated = SafeSlideId(slide) == 0
                    };
                }
                else if (slide != null &&
                         PowerPointFidelity.Classify(capability) ==
                             PowerPointFidelity.SnapshotNeed.DeletedSlide)
                {
                    // DeletedSlide evidence only: a deleted slide
                    // (shapes, animation, notes) cannot be faithfully
                    // recreated, so Reject stays disabled — but the
                    // journal now records what was deleted instead
                    // of nothing at all.
                    preview.JournalSnapshot = new JournalSnapshot
                    {
                        Kind = JournalRevertKind.PowerPointSlideState,
                        CapabilityId = capability,
                        SlideIndex = slide.SlideIndex,
                        SlideId = SafeSlideId(slide),
                        BeforeText = GetSlideTitle(slide),
                        SlideBefore = CaptureSlideState(slide),
                        Truncated = true
                    };
                }
                else if (slide != null && (capability == "notes.set" || capability == "notes.clear"))
                {
                    preview.JournalSnapshot = NotesSnapshot(slide,
                        capability == "notes.clear" ? "" : Convert.ToString(args["text"]) ?? "",
                        capability != "notes.clear");
                    _pendingTextSnapshot = preview.JournalSnapshot;
                    _pendingTextArgs = argumentsJson;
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
                    _pendingTextSnapshot = preview.JournalSnapshot;
                    _pendingTextArgs = argumentsJson;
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
                        {
                            // The apply also runs the script design
                            // (alignment/direction/Dari font): capture
                            // that format too, or Reject restored the
                            // old text in the new RTL/font look and
                            // claimed success.
                            Ppt.Shape target = shape;
                            try
                            {
                                if (capability == "table.cell_text")
                                    target = shape.Table.Cell(row, column).Shape;
                            }
                            catch { target = shape; }
                            string afterText =
                                Convert.ToString(args["text"]) ?? "";
                            bool persian = Agent.Database.DesignSystem
                                .IsPersianText(afterText);
                            var formatBefore = CaptureShapeState(target);
                            var formatFields = PowerPointFidelity
                                .TextDesignChangedFields(formatBefore,
                                    persian);
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.PowerPointShapeText,
                                CapabilityId = capability,
                                SlideIndex = slide.SlideIndex,
                                SlideId = SafeSlideId(slide),
                                ShapeName = shape.Name,
                                ShapeId = SafeShapeId(shape),
                                TableRow = capability == "table.cell_text" ? row : 0,
                                TableColumn = capability == "table.cell_text" ? column : 0,
                                BeforeText = beforeText,
                                // After-text guard: revert refuses if the
                                // user edited the shape since (Word parity).
                                AfterText = afterText,
                                ShapeBefore = formatFields.Count > 0
                                    ? formatBefore : null,
                                ShapeAfter = formatFields.Count > 0
                                    ? PowerPointFidelity
                                        .ExpectedTextDesignAfter(
                                            formatBefore, persian,
                                            Agent.Database.DesignSystem
                                                .Ppt.PlanFor(true).FontName)
                                    : null,
                                ChangedFields = formatFields.Count > 0
                                    ? formatFields : null,
                                Truncated = beforeText.Length > 20000 ||
                                (beforeText.Length > 0 &&
                                    formatBefore.RichTextFormat == null) ||
                                PowerPointFidelity
                                    .TextDesignUnrestorable(
                                        formatBefore, persian) ||
                                TextRangeUnrestorable(target,
                                    target.TextFrame.TextRange)
                            };
                            _pendingTextSnapshot =
                                preview.JournalSnapshot;
                            _pendingTextArgs = argumentsJson;
                        }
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
        /// <summary>True when the range's before-text cannot be
        /// faithfully restored from plain text: mixed font runs or
        /// a run with a click/mouse-over action (hyperlink) would
        /// be flattened/dropped by Reject. Runs(i) past the end
        /// returns the last run, so stop when Start stops
        /// advancing or the covered length reaches the text.</summary>
        private static bool TextRangeUnrestorable(
            Ppt.Shape shape, Ppt.TextRange range)
        {
            try
            {
                if (range == null || shape == null) return true;
                string text = range.Text ?? "";
                if (text.Length == 0) return false;
                var signatures = new List<string>();
                var paragraphSignatures = new List<string>();
                int covered = 0, lastStart = -1;
                for (int i = 1; i <= 10000 && covered < text.Length; i++)
                {
                    var run = range.Runs(i, 1);
                    if (run == null || run.Start == lastStart) break;
                    lastStart = run.Start;
                    string runText = run.Text ?? "";
                    if (runText.Length == 0) break;
                    covered += runText.Length;
                    var font = run.Font;
                    // Complex-script font included: Dari runs can
                    // differ only there and still flatten on Reject.
                    // Underline/superscript/subscript too: one
                    // underlined word probed "uniform" and Reject
                    // flattened it while claiming success.
                    var invF = System.Globalization.CultureInfo
                        .InvariantCulture;
                    string sig = (font.Name ?? "") + "|" +
                        (font.NameComplexScript ?? "") + "|" +
                        font.Size.ToString(invF) + "|" +
                        (int)font.Bold + "|" + (int)font.Italic + "|" +
                        OleText(font.Color.RGB) + "|" +
                        (int)font.Underline + "|" +
                        (int)font.Superscript + "|" +
                        (int)font.Subscript + "|" +
                        (font.NameFarEast ?? "") + "|" +
                        (font.NameOther ?? "") + "|" +
                        font.BaselineOffset.ToString("F3", invF) +
                        "|" + (int)font.Emboss + "|" +
                        (int)font.Shadow;
                    // Font2 particles (db0507d27): legacy Font
                    // cannot see all-caps/small-caps, strike,
                    // kerning/spacing, underline style/colour,
                    // highlight, glow/reflection or word-art,
                    // so one such word in uniform legacy text
                    // was claimed reversible and Reject
                    // flattened it. Unreadable Font2 throws
                    // into the fail-closed catch.
                    var font2 = shape.TextFrame2.TextRange
                        .Characters[run.Start, runText.Length]
                        .Font;
                    sig += "|" + (int)font2.Allcaps + "|" +
                        (int)font2.Smallcaps + "|" +
                        (int)font2.Caps + "|" +
                        (int)font2.Strike + "|" +
                        (int)font2.DoubleStrikeThrough + "|" +
                        font2.Kerning.ToString("F2", invF) + "|" +
                        font2.Spacing.ToString("F2", invF) + "|" +
                        (int)font2.UnderlineStyle + "|" +
                        OleText(font2.UnderlineColor.RGB) + "|" +
                        OleText(font2.Highlight.RGB) + "|" +
                        font2.Glow.Radius.ToString("F2", invF) +
                        "|" + OleText(font2.Glow.Color.RGB) +
                        "|" + font2.Glow.Transparency
                            .ToString("F3", invF) +
                        "|" + (int)font2.Reflection.Type +
                        "|" + font2.Reflection.Size
                            .ToString("F2", invF) +
                        "|" + font2.Reflection.Transparency
                            .ToString("F3", invF) +
                        "|" + font2.Reflection.Offset
                            .ToString("F2", invF) +
                        "|" + font2.Reflection.Blur
                            .ToString("F2", invF) +
                        "|" + ((int)font2.SoftEdgeFormat)
                            .ToString("F2", invF) + "|" +
                        (int)font2.WordArtformat + "|" +
                        (int)font2.Equalize + "|" +
                        // LanguageID (db0807d27) was captured/
                        // restored/fingerprinted but never
                        // probed: mixed-language runs probed
                        // uniform and Reject flattened them.
                        (int)((dynamic)font2).LanguageID + "|" +
                        (font2.NameAscii ?? "") + "|" +
                        (font2.NameComplexScript ?? "") + "|" +
                        (font2.NameFarEast ?? "") + "|" +
                        (font2.NameOther ?? "") + "|" +
                        Font2FillLineShadowSignature(font2, invF);
                    // Paragraph alignment/bullet/indent/spacing
                    // per run: the snapshot keeps one whole-range
                    // alignment only.
                    var inv2 = System.Globalization.CultureInfo
                        .InvariantCulture;
                    paragraphSignatures.Add(
                        (int)run.ParagraphFormat.Alignment + "|" +
                        (int)run.ParagraphFormat.Bullet.Visible + "|" +
                        // Bullet kind/character/font/size/
                        // relative size and line rules/direction
                        // (db0507d27): only bullet visibility was
                        // signed, so a numbered-vs-bulleted or
                        // RTL paragraph probed uniform.
                        (int)run.ParagraphFormat.Bullet.Type + "|" +
                        run.ParagraphFormat.Bullet.Character + "|" +
                        (run.ParagraphFormat.Bullet.Font.Name
                            ?? "") + "|" +
                        run.ParagraphFormat.Bullet.Font.Size
                            .ToString("F2", inv2) + "|" +
                        run.ParagraphFormat.Bullet.RelativeSize
                            .ToString("F3", inv2) + "|" +
                        run.IndentLevel + "|" +
                        run.ParagraphFormat.SpaceBefore
                            .ToString("F2", inv2) + "|" +
                        run.ParagraphFormat.SpaceAfter
                            .ToString("F2", inv2) + "|" +
                        run.ParagraphFormat.SpaceWithin
                            .ToString("F2", inv2) + "|" +
                        (int)run.ParagraphFormat.LineRuleWithin +
                        "|" +
                        (int)run.ParagraphFormat.TextDirection +
                        "|" +
                        // ParagraphFormat2 + remaining legacy
                        // particles (db0537d27): indents, tab
                        // stops, bullet use-text/start/colour,
                        // line rules, baseline, hanging were
                        // unsigned, so mixed indented/tabbed
                        // paragraphs probed uniform.
                        (int)run.ParagraphFormat.LineRuleBefore +
                        "|" +
                        (int)run.ParagraphFormat.LineRuleAfter +
                        "|" +
                        (int)run.ParagraphFormat.BaseLineAlignment +
                        "|" +
                        (int)run.ParagraphFormat
                            .HangingPunctuation + "|" +
                        run.ParagraphFormat.Bullet.StartValue +
                        "|" +
                        OleText(run.ParagraphFormat.Bullet.Font
                            .Color.RGB) + "|" +
                        ParagraphFormat2Signature(shape, run.Start,
                            runText.Length));
                    foreach (Ppt.PpMouseActivation act in new[]
                        { Ppt.PpMouseActivation.ppMouseClick,
                          Ppt.PpMouseActivation.ppMouseOver })
                        if (run.ActionSettings[act].Action !=
                            Ppt.PpActionType.ppActionNone)
                            sig += "#action";
                    signatures.Add(sig);
                }
                bool failed = covered < text.Length;
                return PowerPointFidelity.TextRunsUnrestorable(
                        signatures, failed) ||
                    PowerPointFidelity.ParagraphFormatUnrestorable(
                        paragraphSignatures, failed);
            }
            catch { return true; }
        }

        /// <summary>Layout-change placeholder probe (see
        /// PowerPointFidelity.LayoutPlaceholderUnrestorable): true
        /// when any content placeholder on the slide carries text
        /// or contained non-text content a layout change could
        /// drop and Reject could not recreate. Date/footer/
        /// slide-number placeholders survive layout changes and are
        /// excluded. Any read failure fails closed.</summary>
        private static bool LayoutPlaceholderUnrestorable(Ppt.Slide slide)
        {
            try
            {
                if (slide == null) return true;
                var content = new List<bool>();
                foreach (Ppt.Shape placeholder in
                        slide.Shapes.Placeholders)
                {
                    var type = placeholder.PlaceholderFormat.Type;
                    if (type == Ppt.PpPlaceholderType
                            .ppPlaceholderDate ||
                        type == Ppt.PpPlaceholderType
                            .ppPlaceholderFooter ||
                        type == Ppt.PpPlaceholderType
                            .ppPlaceholderSlideNumber ||
                        type == Ppt.PpPlaceholderType
                            .ppPlaceholderHeader)
                        continue;
                    bool hasContent = false;
                    try
                    {
                        var contained = placeholder
                            .PlaceholderFormat.ContainedType;
                        // SmartArt/OLE/ink/canvas content is not
                        // in TextRange.Text either: probing them
                        // empty journalled a layout change that
                        // drops the diagram/object as revertible.
                        if (contained ==
                                Office.MsoShapeType.msoChart ||
                            contained ==
                                Office.MsoShapeType.msoTable ||
                            contained ==
                                Office.MsoShapeType.msoPicture ||
                            contained ==
                                Office.MsoShapeType.msoLinkedPicture ||
                            contained ==
                                Office.MsoShapeType.msoMedia ||
                            contained ==
                                Office.MsoShapeType.msoSmartArt ||
                            contained ==
                                Office.MsoShapeType
                                    .msoEmbeddedOLEObject ||
                            contained ==
                                Office.MsoShapeType
                                    .msoLinkedOLEObject ||
                            contained ==
                                Office.MsoShapeType.msoInk ||
                            contained ==
                                Office.MsoShapeType.msoCanvas)
                            hasContent = true;
                    }
                    // Doc promises fail-closed: a thrown read is
                    // content we cannot prove restorable.
                    catch { hasContent = true; }
                    if (!hasContent &&
                        placeholder.HasTextFrame ==
                            Office.MsoTriState.msoTrue)
                    {
                        string text = placeholder.TextFrame
                            .TextRange.Text ?? "";
                        hasContent = text.Trim().Length > 0;
                    }
                    content.Add(hasContent);
                }
                return PowerPointFidelity
                    .LayoutPlaceholderUnrestorable(content, false);
            }
            catch { return true; }
        }

        /// <summary>Merged-cell probe for table row/column rebuild:
        /// a cell wider/taller than its column/row is merged, and
        /// deleting/re-adding a row or column from text alone
        /// cannot recreate the span. Read failure fails closed
        /// for structural deletes only (caller decides).</summary>
        private static bool TableHasMergedCells(Ppt.Shape shape)
        {
            try
            {
                var table = shape.Table;
                for (int r = 1; r <= table.Rows.Count; r++)
                    for (int c = 1; c <= table.Columns.Count; c++)
                    {
                        var cellShape = table.Cell(r, c).Shape;
                        if (cellShape.Width >
                                table.Columns[c].Width + 1f ||
                            cellShape.Height >
                                table.Rows[r].Height + 1f)
                            return true;
                    }
                return false;
            }
            catch { return true; }
        }

        /// <summary>ParagraphFormat2 particles over one span
        /// (db0537d27): indents, default tab stop, every tab
        /// stop, bullet use-text flags. Throws on unreadable
        /// state; callers fail closed.</summary>
        private static string ParagraphFormat2Signature(
            Ppt.Shape shape, int start, int length)
        {
            var inv = System.Globalization.CultureInfo
                .InvariantCulture;
            var pf2 = shape.TextFrame2.TextRange
                .Characters[start, length].ParagraphFormat;
            var sb = new StringBuilder();
            sb.Append(pf2.FirstLineIndent.ToString("F2", inv))
              .Append('|')
              .Append(pf2.LeftIndent.ToString("F2", inv))
              .Append('|')
              .Append(pf2.RightIndent.ToString("F2", inv))
              .Append('|')
              .Append(pf2.TabStops.DefaultSpacing.ToString("F2", inv))
              .Append('|')
              .Append(((int)pf2.Bullet.UseTextColor)
                  .ToString(inv)).Append('|')
              .Append(((int)pf2.Bullet.UseTextFont)
                  .ToString(inv)).Append('|');
            if (pf2.TabStops.Count > 32)
                throw new InvalidOperationException(
                    "Too many tab stops to sign faithfully.");
            for (int i = 1; i <= pf2.TabStops.Count; i++)
                sb.Append(pf2.TabStops.Item(i).Position
                        .ToString("F2", inv)).Append(':')
                  .Append(((int)pf2.TabStops.Item(i).Type)
                      .ToString(inv)).Append(';');
            return sb.ToString();
        }

        /// <summary>Font2 Fill/Line/Shadow signature
        /// (db0607d27): text fill, outline and shadow were
        /// invisible to probe/fingerprint/capture, so one
        /// gradient/outlined/shadowed word probed uniform and
        /// Reject flattened it. Throws on unreadable state;
        /// probe fails closed, fingerprint wraps in
        /// SlideHashText.</summary>
        private static string Font2FillLineShadowSignature(
            Office.Font2 font2,
            System.Globalization.CultureInfo inv)
        {
            return ((int)font2.Fill.Type).ToString(inv) + "|" +
                font2.Fill.ForeColor.RGB.ToString(inv) + "|" +
                font2.Fill.BackColor.RGB.ToString(inv) + "|" +
                font2.Fill.Transparency.ToString("F3", inv) + "|" +
                ((int)font2.Line.Visible).ToString(inv) + "|" +
                font2.Line.Weight.ToString("F2", inv) + "|" +
                font2.Line.ForeColor.RGB.ToString(inv) + "|" +
                font2.Line.BackColor.RGB.ToString(inv) + "|" +
                ((int)font2.Line.DashStyle).ToString(inv) + "|" +
                ((int)font2.Line.Style).ToString(inv) + "|" +
                ((int)font2.Shadow.Visible).ToString(inv) + "|" +
                ((int)font2.Shadow.Type).ToString(inv) + "|" +
                font2.Shadow.ForeColor.RGB.ToString(inv) + "|" +
                font2.Shadow.Transparency.ToString("F3", inv) +
                "|" + font2.Shadow.Blur.ToString("F2", inv) +
                "|" + font2.Shadow.OffsetX.ToString("F2", inv) +
                "|" + font2.Shadow.OffsetY.ToString("F2", inv) +
                "|" + ((int)font2.Shadow.RotateWithShape)
                    .ToString(inv) + "|" +
                font2.Shadow.Size.ToString("F2", inv) + "|" +
                ((int)font2.Shadow.Style).ToString(inv);
        }

        /// <summary>Capture uniform Font2/ParagraphFormat2
        /// particles for the whole text range (db0537d27), or
        /// null when mixed/unreadable. See
        /// PowerPointFidelity.RichTextFormatEncode.</summary>
        private static string CaptureRichTextFormat(Ppt.Shape shape)
        {
            try
            {
                if (shape == null || shape.HasTextFrame !=
                        Office.MsoTriState.msoTrue) return null;
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                var range2 = shape.TextFrame2.TextRange;
                var font2 = range2.Font;
                var pf2 = range2.ParagraphFormat;
                var pf = shape.TextFrame.TextRange.ParagraphFormat;
                if (pf2.TabStops.Count > 32) return null;
                var tabs = new StringBuilder();
                for (int i = 1; i <= pf2.TabStops.Count; i++)
                {
                    if (i > 1) tabs.Append(';');
                    tabs.Append(pf2.TabStops.Item(i).Position
                            .ToString("F2", inv)).Append(':')
                        .Append(((int)pf2.TabStops.Item(i).Type)
                            .ToString(inv));
                }
                var particles = new string[]
                {
                    ((int)font2.Allcaps).ToString(inv),
                    ((int)font2.Smallcaps).ToString(inv),
                    ((int)font2.Caps).ToString(inv),
                    ((int)font2.Strike).ToString(inv),
                    ((int)font2.DoubleStrikeThrough).ToString(inv),
                    font2.Kerning.ToString("F2", inv),
                    font2.Spacing.ToString("F2", inv),
                    ((int)font2.UnderlineStyle).ToString(inv),
                    font2.UnderlineColor.RGB.ToString(inv),
                    font2.Highlight.RGB.ToString(inv),
                    font2.Glow.Radius.ToString("F2", inv),
                    font2.Glow.Color.RGB.ToString(inv),
                    ((int)font2.Reflection.Type).ToString(inv),
                    ((int)font2.WordArtformat).ToString(inv),
                    ((int)font2.Equalize).ToString(inv),
                    ((int)((dynamic)font2).LanguageID).ToString(inv),
                    ((int)font2.SoftEdgeFormat).ToString(inv),
                    pf2.FirstLineIndent.ToString("F2", inv),
                    pf2.LeftIndent.ToString("F2", inv),
                    pf2.RightIndent.ToString("F2", inv),
                    pf2.TabStops.DefaultSpacing.ToString("F2", inv),
                    tabs.ToString(),
                    ((int)pf.BaseLineAlignment).ToString(inv),
                    ((int)pf.HangingPunctuation).ToString(inv),
                    pf.SpaceBefore.ToString("F2", inv),
                    pf.SpaceAfter.ToString("F2", inv),
                    pf.SpaceWithin.ToString("F3", inv),
                    ((int)pf.LineRuleWithin).ToString(inv),
                    ((int)pf.LineRuleBefore).ToString(inv),
                    ((int)pf.LineRuleAfter).ToString(inv),
                    ((int)pf.Bullet.Type).ToString(inv),
                    pf.Bullet.Character.ToString(inv),
                    pf.Bullet.Font.Name ?? "",
                    pf.Bullet.Font.Size.ToString("F2", inv),
                    pf.Bullet.Font.Color.RGB.ToString(inv),
                    pf.Bullet.RelativeSize.ToString("F3", inv),
                    pf.Bullet.StartValue.ToString(inv),
                    ((int)pf2.Bullet.UseTextColor).ToString(inv),
                    ((int)pf2.Bullet.UseTextFont).ToString(inv),
                    ((int)pf.Bullet.Visible).ToString(inv),
                    ((int)font2.Fill.Type).ToString(inv),
                    font2.Fill.ForeColor.RGB.ToString(inv),
                    font2.Fill.BackColor.RGB.ToString(inv),
                    font2.Fill.Transparency.ToString("F3", inv),
                    ((int)font2.Line.Visible).ToString(inv),
                    font2.Line.Weight.ToString("F2", inv),
                    font2.Line.ForeColor.RGB.ToString(inv),
                    font2.Line.BackColor.RGB.ToString(inv),
                    ((int)font2.Line.DashStyle).ToString(inv),
                    ((int)font2.Line.Style).ToString(inv),
                    ((int)font2.Shadow.Visible).ToString(inv),
                    ((int)font2.Shadow.Type).ToString(inv),
                    font2.Shadow.ForeColor.RGB.ToString(inv),
                    font2.Shadow.Transparency.ToString("F3", inv),
                    font2.Shadow.Blur.ToString("F2", inv),
                    font2.Shadow.OffsetX.ToString("F2", inv),
                    font2.Shadow.OffsetY.ToString("F2", inv),
                    ((int)font2.Shadow.RotateWithShape)
                        .ToString(inv),
                    font2.Shadow.Size.ToString("F2", inv),
                    ((int)font2.Shadow.Style).ToString(inv),
                    // Glow/Reflection tail (db0737d27):
                    // transparency/size/offset/blur were
                    // invisible to capture/restore/read-back.
                    font2.Glow.Transparency.ToString("F3", inv),
                    font2.Reflection.Size.ToString("F2", inv),
                    font2.Reflection.Transparency
                        .ToString("F3", inv),
                    font2.Reflection.Offset.ToString("F2", inv),
                    font2.Reflection.Blur.ToString("F2", inv)
                };
                return PowerPointFidelity
                    .RichTextFormatEncode(particles);
            }
            catch { return null; }
        }

        /// <summary>Write captured rich particles back and verify
        /// by re-capture; false when PowerPoint normalizes a
        /// particle away (honest read-back failure, never a
        /// claimed faithful restore).</summary>
        private static bool RestoreRichTextFormat(Ppt.Shape shape,
            string encoded)
        {
            string[] p;
            if (shape == null || !PowerPointFidelity
                    .TryRichTextFormatDecode(encoded, out p))
                return false;
            var inv = System.Globalization.CultureInfo
                .InvariantCulture;
            Func<int, Office.MsoTriState> tri = i =>
                int.Parse(p[i], inv) == -1
                    ? Office.MsoTriState.msoTrue
                    : Office.MsoTriState.msoFalse;
            Func<int, float> num = i => float.Parse(p[i], inv);
            var range2 = shape.TextFrame2.TextRange;
            var font2 = range2.Font;
            var pf2 = range2.ParagraphFormat;
            var pf = shape.TextFrame.TextRange.ParagraphFormat;
            // WordArtFormat is a preset text effect
            // (db0807d27): writing it after Kerning/Spacing/
            // Glow/Reflection/SoftEdge/Fill/Line/Shadow can
            // reset those particles to the preset, so the
            // preset lands first and every captured particle
            // below overrides it. Read-back proves the result.
            font2.WordArtformat = (Office.MsoPresetTextEffect)
                int.Parse(p[13], inv);
            font2.Allcaps = tri(0);
            font2.Smallcaps = tri(1);
            font2.Caps = (Office.MsoTextCaps)int.Parse(p[2], inv);
            font2.Strike = (Office.MsoTextStrike)int.Parse(p[3], inv);
            font2.DoubleStrikeThrough = tri(4);
            font2.Kerning = num(5);
            font2.Spacing = num(6);
            font2.UnderlineStyle = (Office.MsoTextUnderlineType)
                int.Parse(p[7], inv);
            // Dormant colours (db0637d27): RGB 0 on an
            // inactive feature means none set, never write
            // it back as explicit black; read-back proves it.
            if (PowerPointFidelity.DormantColorShouldWrite(
                    int.Parse(p[7], inv) != 0,
                    int.Parse(p[8], inv)))
                font2.UnderlineColor.RGB =
                    int.Parse(p[8], inv);
            // Highlight 0 = none (db0607d27): never write it
            // back; read-back capture proves the none state.
            if (PowerPointFidelity.HighlightShouldWrite(
                    int.Parse(p[9], inv)))
                font2.Highlight.RGB = int.Parse(p[9], inv);
            // Dormant glow particles BEFORE Radius
            // (db0737d27): Radius is the activation
            // particle (0 = no glow); writing it first then
            // a dormant colour could re-create the glow, and
            // radius >0 would activate with the stale colour.
            // Radius is asserted last, read-back proves it.
            if (PowerPointFidelity.DormantColorShouldWrite(num(10) > 0,
                    int.Parse(p[11], inv)))
                font2.Glow.Color.RGB = int.Parse(p[11], inv);
            if (p.Length == PowerPointFidelity
                    .RichTextFormatParticleCount)
                font2.Glow.Transparency = num(60);
            font2.Glow.Radius = num(10);
            // Dormant reflection particles BEFORE Type
            // (db0737d27), same rule: Type=none asserted
            // last so a size/blur write cannot re-activate
            // a reflection the capture never had. Type is
            // always written: none must undo a mutated
            // active reflection.
            if (p.Length == PowerPointFidelity
                    .RichTextFormatParticleCount)
            {
                font2.Reflection.Size = num(61);
                font2.Reflection.Transparency = num(62);
                font2.Reflection.Offset = num(63);
                font2.Reflection.Blur = num(64);
            }
            font2.Reflection.Type = (Office.MsoReflectionType)
                int.Parse(p[12], inv);
            font2.Equalize = tri(14);
            ((dynamic)font2).LanguageID = (Office.MsoLanguageID)
                int.Parse(p[15], inv);
            // SoftEdge Radius is its sole particle and its
            // activation (0 = none): always written so a
            // mutated active soft edge is undone (db0737d27).
            font2.SoftEdgeFormat = (Office.MsoSoftEdgeType)(int)num(16);
            pf2.FirstLineIndent = num(17);
            pf2.LeftIndent = num(18);
            pf2.RightIndent = num(19);
            pf2.TabStops.DefaultSpacing = num(20);
            int guard = 0;
            while (pf2.TabStops.Count > 0 && guard++ < 64)
                pf2.TabStops.Item(1).Clear();
            if (p[21].Length > 0)
                foreach (string stop in p[21].Split(';'))
                {
                    string[] pair = stop.Split(':');
                    pf2.TabStops.Add(
                        (Office.MsoTabStopType)
                            int.Parse(pair[1], inv),
                        float.Parse(pair[0], inv));
                }
            pf.BaseLineAlignment = (Ppt.PpBaselineAlignment)
                int.Parse(p[22], inv);
            pf.HangingPunctuation = tri(23);
            pf.SpaceBefore = num(24);
            pf.SpaceAfter = num(25);
            pf.SpaceWithin = num(26);
            pf.LineRuleWithin = (Office.MsoTriState)
                int.Parse(p[27], inv);
            pf.LineRuleBefore = (Office.MsoTriState)
                int.Parse(p[28], inv);
            pf.LineRuleAfter = (Office.MsoTriState)
                int.Parse(p[29], inv);
            pf.Bullet.Type = (Ppt.PpBulletType)
                int.Parse(p[30], inv);
            // No bullet type: the remaining bullet particles
            // are dormant; writing them can throw or mutate
            // dormant state (db0637d27).
            if (PowerPointFidelity.BulletParticlesShouldWrite(
                    int.Parse(p[30], inv)))
            {
                pf.Bullet.Character = int.Parse(p[31], inv);
                if (p[32].Length > 0)
                    pf.Bullet.Font.Name = p[32];
                pf.Bullet.Font.Size = num(33);
                if (PowerPointFidelity
                        .DormantColorShouldWrite(
                            int.Parse(p[39], inv) == -1 &&
                            int.Parse(p[37], inv) == 0,
                            int.Parse(p[34], inv)))
                    pf.Bullet.Font.Color.RGB =
                        int.Parse(p[34], inv);
                pf.Bullet.RelativeSize = num(35);
                pf.Bullet.StartValue = int.Parse(p[36], inv);
                pf2.Bullet.UseTextColor = tri(37);
                pf2.Bullet.UseTextFont = tri(38);
            }
            pf.Bullet.Visible = tri(39);
            if (p.Length >= PowerPointFidelity
                    .RichTextFormatPreviousParticleCount)
            {
                if (int.Parse(p[40], inv) == 5)
                    font2.Fill.Background();
                else
                {
                    font2.Fill.Solid();
                    font2.Fill.ForeColor.RGB =
                        int.Parse(p[41], inv);
                }
                if (PowerPointFidelity.DormantColorShouldWrite(false,
                        int.Parse(p[42], inv)))
                    font2.Fill.BackColor.RGB =
                        int.Parse(p[42], inv);
                // Dormant transparency (db0707d27): 0 under a
                // background fill is none/default; never write
                // it back over Fill.Background().
                if (PowerPointFidelity
                        .DormantParticleShouldWrite(
                            int.Parse(p[40], inv) != 5, num(43)))
                    font2.Fill.Transparency = num(43);
                // Dormant line particles BEFORE Visible
                // (db0707d27): a weight/dash/style write on an
                // invisible line must not re-activate it;
                // Visible is asserted last, read-back proves it.
                font2.Line.Weight = num(45);
                if (PowerPointFidelity.DormantColorShouldWrite(
                        int.Parse(p[44], inv) == -1,
                        int.Parse(p[46], inv)))
                    font2.Line.ForeColor.RGB =
                        int.Parse(p[46], inv);
                if (PowerPointFidelity.DormantColorShouldWrite(
                        int.Parse(p[44], inv) == -1,
                        int.Parse(p[47], inv)))
                    font2.Line.BackColor.RGB =
                        int.Parse(p[47], inv);
                font2.Line.DashStyle = (Office.MsoLineDashStyle)
                    int.Parse(p[48], inv);
                font2.Line.Style = (Office.MsoLineStyle)
                    int.Parse(p[49], inv);
                font2.Line.Visible = tri(44);
                // Dormant shadow particles BEFORE Visible
                // (db0707d27), same rule as the line above.
                font2.Shadow.Type = (Office.MsoShadowType)
                    int.Parse(p[51], inv);
                if (PowerPointFidelity.DormantColorShouldWrite(
                        int.Parse(p[50], inv) == -1,
                        int.Parse(p[52], inv)))
                    font2.Shadow.ForeColor.RGB =
                        int.Parse(p[52], inv);
                font2.Shadow.Transparency = num(53);
                font2.Shadow.Blur = num(54);
                font2.Shadow.OffsetX = num(55);
                font2.Shadow.OffsetY = num(56);
                font2.Shadow.RotateWithShape = tri(57);
                font2.Shadow.Size = num(58);
                font2.Shadow.Style = (Office.MsoShadowStyle)
                    int.Parse(p[59], inv);
                font2.Shadow.Visible = tri(50);
            }
            string recaptured = CaptureRichTextFormat(shape);
            if (p.Length < PowerPointFidelity
                    .RichTextFormatParticleCount)
            {
                // Legacy entry (40 or 60 particles): verify
                // exactly the particles it captured, not a
                // tail it never knew (db0737d27).
                string[] now;
                return PowerPointFidelity
                        .TryRichTextFormatDecode(recaptured,
                            out now) &&
                    string.Equals(string.Join("\u001f", now, 0,
                            p.Length),
                        encoded, StringComparison.Ordinal);
            }
            return string.Equals(recaptured, encoded,
                StringComparison.Ordinal);
        }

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
            // Full shadow particles (db0837d27), each isolated:
            // one unreadable particle must not lose the rest.
            try { state.ShadowType = (int)shape.Shadow.Type; } catch { }
            try { state.ShadowStyle = (int)shape.Shadow.Style; } catch { }
            try { state.ShadowColorOle = OleText(shape.Shadow.ForeColor.RGB); } catch { }
            try { state.ShadowBlur = shape.Shadow.Blur; } catch { }
            try { state.ShadowOffsetX = shape.Shadow.OffsetX; } catch { }
            try { state.ShadowOffsetY = shape.Shadow.OffsetY; } catch { }
            try { state.ShadowTransparency = shape.Shadow.Transparency; } catch { }
            try { state.ShadowSize = shape.Shadow.Size; } catch { }
            try { state.ShadowRotateWithShape = TriState(shape.Shadow.RotateWithShape); } catch { }
            try { state.HorizontalFlip = TriState(shape.HorizontalFlip); } catch { }
            try { state.VerticalFlip = TriState(shape.VerticalFlip); } catch { }
            try { state.ZOrderPosition = shape.ZOrderPosition; } catch { }
            try
            {
                state.FillType = (int)shape.Fill.Type;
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
            // Dormant fill colour (db0837d27): read even under
            // a background fill, in its own try, so Reject can
            // restore the colour the user had parked there.
            try { state.FillColorOle = OleText(shape.Fill.ForeColor.RGB); }
            catch { }
            // Line dash/style/back/transparency (db0837d27).
            try { state.LineDashStyle = (int)shape.Line.DashStyle; }
            catch { }
            try { state.LineStyle = (int)shape.Line.Style; }
            catch { }
            try { state.LineBackColorOle = OleText(shape.Line.BackColor.RGB); }
            catch { }
            try { state.LineTransparency = shape.Line.Transparency; }
            catch { }
            // Fill back/theme + arrowheads + ThreeD
            // (db0907d27), each isolated like the shadow set.
            try { state.FillBackColorOle = OleText(shape.Fill.BackColor.RGB); } catch { }
            try { state.FillForeThemeColor = (int)shape.Fill.ForeColor.ObjectThemeColor; } catch { }
            try { state.FillForeTintAndShade = shape.Fill.ForeColor.TintAndShade; } catch { }
            try { state.FillForeBrightness = shape.Fill.ForeColor.Brightness; } catch { }
            try { state.FillBackThemeColor = (int)shape.Fill.BackColor.ObjectThemeColor; } catch { }
            try { state.FillBackTintAndShade = shape.Fill.BackColor.TintAndShade; } catch { }
            try { state.FillBackBrightness = shape.Fill.BackColor.Brightness; } catch { }
            try { state.LineBeginArrowStyle = (int)shape.Line.BeginArrowheadStyle; } catch { }
            try { state.LineBeginArrowLength = (int)shape.Line.BeginArrowheadLength; } catch { }
            try { state.LineBeginArrowWidth = (int)shape.Line.BeginArrowheadWidth; } catch { }
            try { state.LineEndArrowStyle = (int)shape.Line.EndArrowheadStyle; } catch { }
            try { state.LineEndArrowLength = (int)shape.Line.EndArrowheadLength; } catch { }
            try { state.LineEndArrowWidth = (int)shape.Line.EndArrowheadWidth; } catch { }
            try { state.ThreeDVisible = TriState(shape.ThreeD.Visible); } catch { }
            try { state.ThreeDBevelTopType = (int)shape.ThreeD.BevelTopType; } catch { }
            try { state.ThreeDBevelBottomType = (int)shape.ThreeD.BevelBottomType; } catch { }
            try { state.ThreeDDepth = shape.ThreeD.Depth; } catch { }
            try { state.ThreeDExtrusionColorOle = OleText(shape.ThreeD.ExtrusionColor.RGB); } catch { }
            try { state.ThreeDContourColorOle = OleText(shape.ThreeD.ContourColor.RGB); } catch { }
            try { state.ThreeDPresetMaterial = (int)shape.ThreeD.PresetMaterial; } catch { }
            try { state.ThreeDRotationX = shape.ThreeD.RotationX; } catch { }
            try { state.ThreeDRotationY = shape.ThreeD.RotationY; } catch { }
            try { state.ThreeDRotationZ = shape.ThreeD.RotationZ; } catch { }
            // Line cap/join + glow/reflection/soft-edge
            // (db0937d27), each isolated.
            try { state.LineCap = (int)((dynamic)shape.Line).Cap; } catch { }
            try { state.LineJoin = (int)((dynamic)shape.Line).Join; } catch { }
            try { state.GlowRadius = shape.Glow.Radius; } catch { }
            try { state.GlowColorOle = OleText(shape.Glow.Color.RGB); } catch { }
            try { state.GlowTransparency = shape.Glow.Transparency; } catch { }
            try { state.ReflectionType = (int)shape.Reflection.Type; } catch { }
            try { state.ReflectionSize = shape.Reflection.Size; } catch { }
            try { state.ReflectionTransparency = shape.Reflection.Transparency; } catch { }
            try { state.ReflectionOffset = shape.Reflection.Offset; } catch { }
            try { state.ReflectionBlur = shape.Reflection.Blur; } catch { }
            try { state.SoftEdgeRadius = shape.SoftEdge.Radius; } catch { }
            // Line theme + ThreeD extra + title/decorative
            // (db1007d27), each isolated.
            try { state.LineForeThemeColor = (int)shape.Line.ForeColor.ObjectThemeColor; } catch { }
            try { state.LineForeTintAndShade = shape.Line.ForeColor.TintAndShade; } catch { }
            try { state.LineForeBrightness = shape.Line.ForeColor.Brightness; } catch { }
            try { state.LineBackThemeColor = (int)shape.Line.BackColor.ObjectThemeColor; } catch { }
            try { state.LineBackTintAndShade = shape.Line.BackColor.TintAndShade; } catch { }
            try { state.LineBackBrightness = shape.Line.BackColor.Brightness; } catch { }
            try { state.ThreeDBevelTopDepth = shape.ThreeD.BevelTopDepth; } catch { }
            try { state.ThreeDBevelTopInset = shape.ThreeD.BevelTopInset; } catch { }
            try { state.ThreeDBevelBottomDepth = shape.ThreeD.BevelBottomDepth; } catch { }
            try { state.ThreeDBevelBottomInset = shape.ThreeD.BevelBottomInset; } catch { }
            try { state.ThreeDContourWidth = shape.ThreeD.ContourWidth; } catch { }
            try { state.ThreeDExtrusionColorType = (int)shape.ThreeD.ExtrusionColorType; } catch { }
            try { state.ThreeDPresetCamera = (int)shape.ThreeD.PresetCamera; } catch { }
            try { state.ThreeDPresetLighting = (int)shape.ThreeD.PresetLighting; } catch { }
            try { state.ThreeDPresetLightingDirection = (int)shape.ThreeD.PresetLightingDirection; } catch { }
            try { state.ThreeDPresetExtrusionDirection = (int)shape.ThreeD.PresetExtrusionDirection; } catch { }
            try { state.ThreeDProjectText = TriState(shape.ThreeD.ProjectText); } catch { }
            try { state.ThreeDPerspective = TriState(shape.ThreeD.Perspective); } catch { }
            try { state.ThreeDFieldOfView = shape.ThreeD.FieldOfView; } catch { }
            try { state.ThreeDLightingAngle = shape.ThreeD.LightAngle; } catch { }
            try { state.ThreeDZ = shape.ThreeD.Z; } catch { }
            try { state.ShapeTitle = shape.Title; } catch { }
            try { state.ShapeDecorative = TriState((Office.MsoTriState)((dynamic)shape).Decorative); } catch { }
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
                    try { state.FontThemeColor = (int)range.Font.Color.ObjectThemeColor; } catch { }
                    try { state.FontTintAndShade = range.Font.Color.TintAndShade; } catch { }
                    try { state.FontBrightness = range.Font.Color.Brightness; } catch { }
                    try { state.TextOrientation = (int)shape.TextFrame.Orientation; } catch { }
                    try { state.TextVerticalAnchor = (int)shape.TextFrame.VerticalAnchor; } catch { }
                    try { state.TextWordWrap = TriState(shape.TextFrame.WordWrap); } catch { }
                    try { state.TextColumnCount = shape.TextFrame2.Column.Number; } catch { }
                    try { state.TextColumnSpacing = shape.TextFrame2.Column.Spacing; } catch { }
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
                    state.RichTextFormat =
                        CaptureRichTextFormat(shape);
                }
            }
            catch { }
            try
            {
                var action = shape.ActionSettings[
                    Ppt.PpMouseActivation.ppMouseClick];
                state.HyperlinkAddress =
                    PowerPointFidelity.HyperlinkCaptureAddress(
                        (int)action.Action,
                        action.Hyperlink == null ? null
                            : action.Hyperlink.Address,
                        action.Hyperlink == null ? null
                            : action.Hyperlink.SubAddress);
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
                    // Isolate each read: one failing member (e.g.
                    // Legend.Position on a legend-less chart type)
                    // must not abort capture of type/series below,
                    // leaving them unknown and the revert refused.
                    try
                    {
                        state.ChartHasTitle = Convert.ToBoolean(
                            ChartMember(chart, "HasTitle")) ? 1 : 0;
                        state.ChartTitle = state.ChartHasTitle == 1
                            ? Convert.ToString(ChartMember(
                                ChartMember(chart, "ChartTitle"),
                                "Text")) ?? ""
                            : "";
                    }
                    catch { state.ChartHasTitle = -1; }
                    try
                    {
                        state.ChartHasLegend = Convert.ToBoolean(
                            ChartMember(chart, "HasLegend")) ? 1 : 0;
                        if (state.ChartHasLegend == 1)
                        {
                            object legendObj =
                                ChartMember(chart, "Legend");
                            if (legendObj != null)
                                state.ChartLegendPosition =
                                    Convert.ToInt32(ChartMember(
                                        legendObj, "Position"));
                        }
                    }
                    catch { state.ChartHasLegend = -1; }
                    try
                    {
                        state.ChartType = Convert.ToInt32(
                            ChartMember(chart, "ChartType"));
                    }
                    catch { }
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
                    // Null = unreadable, never "": recording a real
                    // cell as blank made revert rewrite it to empty.
                    string text = null;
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
                // Duplicate layout names: first-match capture
                // recorded the wrong layout and Reject restored
                // it while read-back still passed. Ambiguous name
                // = unknown index = no layout revert offered.
                int layoutMatches = 0, layoutMatch = 0;
                for (int i = 1; i <= layouts.Count; i++)
                    if (string.Equals(layouts[i].Name, state.LayoutName,
                            StringComparison.Ordinal))
                    { layoutMatches++; layoutMatch = i; }
                if (layoutMatches == 1)
                    state.LayoutIndex = layoutMatch;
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
                    if (LayoutPlaceholderUnrestorable(slide))
                        truncated = true;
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
                    if (LayoutPlaceholderUnrestorable(slide))
                        truncated = true;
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
                // Partial stamp (banding flags/widths unread, -1):
                // revert would report success without restoring
                // them. Truncate so Reject is not offered.
                bool truncated = before.CellTexts.Count > 400 ||
                    before.CellTexts.Exists(t => t == null) ||
                    before.HorzBanding < 0 || before.VertBanding < 0 ||
                    before.FirstRow < 0 || before.LastRow < 0 ||
                    before.FirstColumn < 0 || before.LastColumn < 0 ||
                    (before.ColumnWidths != null &&
                     before.ColumnWidths.Exists(w => w < 0)) ||
                    (before.RowHeights != null &&
                     before.RowHeights.Exists(h => h < 0));
                int totalChars = 0;
                foreach (string cellText in before.CellTexts)
                    totalChars += cellText == null ? 0 : cellText.Length;
                if (totalChars > 20000) truncated = true;
                // Text-only row/column rebuild (see
                // PowerPointFidelity.TableRebuildUnrestorable):
                // deleted text cells lose fill/borders/runs, and a
                // merged span anywhere cannot be recreated.
                if (PowerPointFidelity.TableRebuildUnrestorable(
                        before, capability, row, column))
                    truncated = true;
                if ((capability == "table.delete_row" ||
                     capability == "table.delete_column") &&
                    TableHasMergedCells(shape))
                    truncated = true;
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
            // Textless font args / empty shape.format
            // (db0937d27): apply now fails closed, but a
            // snapshot claiming those fields would guard
            // against a change that never lands. Evidence
            // only, like the gradient-fill case above.
            if (capability == "shape.format")
            {
                bool wantsFont =
                    changed.Contains("FontColorOle") ||
                    changed.Contains("FontSize") ||
                    changed.Contains("Bold");
                bool hasText = false;
                try
                {
                    hasText = target.HasTextFrame ==
                        Office.MsoTriState.msoTrue;
                }
                catch { }
                if (changed.Count == 0 ||
                    (wantsFont && !hasText))
                    shapeTruncated = true;
            }
            // Unknown cap/join/effect particle (db0937d27):
            // evidence only rather than a guard that can
            // never match.
            foreach (string field in changed)
                if ((field == "LineCap" || field == "LineJoin" ||
                     field.StartsWith("Glow") ||
                     field.StartsWith("Reflection") ||
                     field == "SoftEdgeRadius" ||
                     field.StartsWith("LineFore") ||
                     field.StartsWith("LineBack") ||
                     field.StartsWith("FontTheme") ||
                     field.StartsWith("FontTint") ||
                     field.StartsWith("FontBrightness") ||
                     field.StartsWith("TextOrientation") ||
                     field.StartsWith("TextVertical") ||
                     field.StartsWith("TextWord") ||
                     field.StartsWith("TextColumn") ||
                     field.StartsWith("ThreeD") ||
                     field.StartsWith("Shadow") ||
                     field == "FillTransparency" ||
                     field.StartsWith("ShapeTitle") ||
                     field.StartsWith("ShapeDecorative")) &&
                    !PowerPointFidelity.ShapeFieldEquals(
                        shapeBefore, shapeBefore, field))
                    shapeTruncated = true;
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
                    case "ShadowType": ok = before.ShadowType >= 0; break;
                    case "ShadowStyle": ok = before.ShadowStyle >= 0; break;
                    case "ShadowColorOle":
                        ok = int.TryParse(before.ShadowColorOle, out ole);
                        break;
                    case "ShadowBlur":
                        ok = IsFinite(before.ShadowBlur) &&
                            before.ShadowBlur >= 0; break;
                    case "ShadowOffsetX":
                        ok = before.ShadowOffsetX.HasValue &&
                            IsFinite(before.ShadowOffsetX.Value); break;
                    case "ShadowOffsetY":
                        ok = before.ShadowOffsetY.HasValue &&
                            IsFinite(before.ShadowOffsetY.Value); break;
                    case "ShadowTransparency":
                        ok = before.ShadowTransparency >= 0 &&
                            before.ShadowTransparency <= 1; break;
                    case "ShadowSize":
                        ok = IsFinite(before.ShadowSize) &&
                            before.ShadowSize >= 0; break;
                    case "ShadowRotateWithShape":
                        ok = IsTri(before.ShadowRotateWithShape); break;
                    case "LineDashStyle":
                        ok = before.LineDashStyle >= 0; break;
                    case "LineStyle":
                        ok = before.LineStyle >= 0; break;
                    case "LineBackColorOle":
                        ok = int.TryParse(before.LineBackColorOle, out ole);
                        break;
                    case "LineTransparency":
                        ok = before.LineTransparency >= 0 &&
                            before.LineTransparency <= 1; break;
                    case "FillBackColorOle":
                        ok = int.TryParse(before.FillBackColorOle,
                            out ole); break;
                    case "FillForeThemeColor":
                        ok = before.FillForeThemeColor >= 0; break;
                    case "FillBackThemeColor":
                        ok = before.FillBackThemeColor >= 0; break;
                    case "FillForeTintAndShade":
                        ok = before.FillForeTintAndShade.HasValue &&
                            Math.Abs(before.FillForeTintAndShade
                                .Value) <= 1; break;
                    case "FillBackTintAndShade":
                        ok = before.FillBackTintAndShade.HasValue &&
                            Math.Abs(before.FillBackTintAndShade
                                .Value) <= 1; break;
                    case "FillForeBrightness":
                        ok = before.FillForeBrightness.HasValue &&
                            before.FillForeBrightness.Value >= 0 &&
                            before.FillForeBrightness.Value <= 1;
                        break;
                    case "FillBackBrightness":
                        ok = before.FillBackBrightness.HasValue &&
                            before.FillBackBrightness.Value >= 0 &&
                            before.FillBackBrightness.Value <= 1;
                        break;
                    case "LineBeginArrowStyle":
                        ok = before.LineBeginArrowStyle >= 0; break;
                    case "LineBeginArrowLength":
                        ok = before.LineBeginArrowLength >= 0; break;
                    case "LineBeginArrowWidth":
                        ok = before.LineBeginArrowWidth >= 0; break;
                    case "LineEndArrowStyle":
                        ok = before.LineEndArrowStyle >= 0; break;
                    case "LineEndArrowLength":
                        ok = before.LineEndArrowLength >= 0; break;
                    case "LineEndArrowWidth":
                        ok = before.LineEndArrowWidth >= 0; break;
                    case "ThreeDVisible":
                        ok = IsTri(before.ThreeDVisible); break;
                    case "ThreeDBevelTopType":
                        ok = before.ThreeDBevelTopType >= 0; break;
                    case "ThreeDBevelBottomType":
                        ok = before.ThreeDBevelBottomType >= 0; break;
                    case "ThreeDDepth":
                        ok = before.ThreeDDepth.HasValue &&
                            IsFinite(before.ThreeDDepth.Value) &&
                            before.ThreeDDepth.Value >= 0; break;
                    case "ThreeDExtrusionColorOle":
                        ok = int.TryParse(
                            before.ThreeDExtrusionColorOle,
                            out ole); break;
                    case "ThreeDContourColorOle":
                        ok = int.TryParse(
                            before.ThreeDContourColorOle,
                            out ole); break;
                    case "ThreeDPresetMaterial":
                        ok = before.ThreeDPresetMaterial >= 0; break;
                    case "ThreeDRotationX":
                        ok = before.ThreeDRotationX.HasValue &&
                            IsFinite(before.ThreeDRotationX.Value);
                        break;
                    case "ThreeDRotationY":
                        ok = before.ThreeDRotationY.HasValue &&
                            IsFinite(before.ThreeDRotationY.Value);
                        break;
                    case "ThreeDRotationZ":
                        ok = before.ThreeDRotationZ.HasValue &&
                            IsFinite(before.ThreeDRotationZ.Value);
                        break;
                    case "LineCap": ok = before.LineCap >= 0; break;
                    case "LineJoin":
                        ok = before.LineJoin >= 0; break;
                    case "GlowRadius":
                        ok = IsFinite(before.GlowRadius) &&
                            before.GlowRadius >= 0; break;
                    case "GlowColorOle":
                        ok = int.TryParse(before.GlowColorOle,
                            out ole); break;
                    case "GlowTransparency":
                        ok = before.GlowTransparency >= 0 &&
                            before.GlowTransparency <= 1; break;
                    case "ReflectionType":
                        ok = before.ReflectionType >= 0; break;
                    case "ReflectionSize":
                        ok = IsFinite(before.ReflectionSize) &&
                            before.ReflectionSize >= 0; break;
                    case "ReflectionTransparency":
                        ok = before.ReflectionTransparency >= 0 &&
                            before.ReflectionTransparency <= 1;
                        break;
                    case "ReflectionOffset":
                        ok = before.ReflectionOffset.HasValue &&
                            IsFinite(before.ReflectionOffset.Value);
                        break;
                    case "ReflectionBlur":
                        ok = IsFinite(before.ReflectionBlur) &&
                            before.ReflectionBlur >= 0; break;
                    case "SoftEdgeRadius":
                        ok = IsFinite(before.SoftEdgeRadius) &&
                            before.SoftEdgeRadius >= 0; break;
                    case "LineForeThemeColor":
                        ok = before.LineForeThemeColor >= 0; break;
                    case "LineBackThemeColor":
                        ok = before.LineBackThemeColor >= 0; break;
                    case "FontThemeColor":
                        ok = before.FontThemeColor >= 0; break;
                    case "TextOrientation":
                        ok = before.TextOrientation >= 0; break;
                    case "TextVerticalAnchor":
                        ok = before.TextVerticalAnchor >= 0; break;
                    case "ThreeDExtrusionColorType":
                        ok = before.ThreeDExtrusionColorType >= 0; break;
                    case "ThreeDPresetCamera":
                        ok = before.ThreeDPresetCamera >= 0; break;
                    case "ThreeDPresetLighting":
                        ok = before.ThreeDPresetLighting >= 0; break;
                    case "ThreeDPresetLightingDirection":
                        ok = before.ThreeDPresetLightingDirection >= 0; break;
                    case "ThreeDPresetExtrusionDirection":
                        ok = before.ThreeDPresetExtrusionDirection >= 0; break;
                    case "LineForeTintAndShade":
                        ok = before.LineForeTintAndShade.HasValue &&
                            Math.Abs(before.LineForeTintAndShade.Value) <= 1;
                        break;
                    case "LineBackTintAndShade":
                        ok = before.LineBackTintAndShade.HasValue &&
                            Math.Abs(before.LineBackTintAndShade.Value) <= 1;
                        break;
                    case "FontTintAndShade":
                        ok = before.FontTintAndShade.HasValue &&
                            Math.Abs(before.FontTintAndShade.Value) <= 1;
                        break;
                    case "LineForeBrightness":
                        ok = before.LineForeBrightness.HasValue &&
                            before.LineForeBrightness.Value >= 0 &&
                            before.LineForeBrightness.Value <= 1; break;
                    case "LineBackBrightness":
                        ok = before.LineBackBrightness.HasValue &&
                            before.LineBackBrightness.Value >= 0 &&
                            before.LineBackBrightness.Value <= 1; break;
                    case "FontBrightness":
                        ok = before.FontBrightness.HasValue &&
                            before.FontBrightness.Value >= 0 &&
                            before.FontBrightness.Value <= 1; break;
                    case "TextWordWrap":
                        ok = IsTri(before.TextWordWrap); break;
                    case "TextColumnCount":
                        ok = before.TextColumnCount >= 1; break;
                    case "TextColumnSpacing":
                        ok = IsFinite(before.TextColumnSpacing) &&
                            before.TextColumnSpacing >= 0; break;
                    case "ShapeTitle":
                        ok = before.ShapeTitle != null; break;
                    case "ShapeDecorative":
                        ok = IsTri(before.ShapeDecorative); break;
                    case "ThreeDProjectText":
                        ok = IsTri(before.ThreeDProjectText);
                        break;
                    case "ThreeDPerspective":
                        ok = IsTri(before.ThreeDPerspective);
                        break;
                    case "ThreeDBevelTopDepth":
                        ok = before.ThreeDBevelTopDepth.HasValue &&
                            IsFinite(before.ThreeDBevelTopDepth.Value);
                        break;
                    case "ThreeDBevelTopInset":
                        ok = before.ThreeDBevelTopInset.HasValue &&
                            IsFinite(before.ThreeDBevelTopInset.Value);
                        break;
                    case "ThreeDBevelBottomDepth":
                        ok = before.ThreeDBevelBottomDepth.HasValue &&
                            IsFinite(before.ThreeDBevelBottomDepth.Value);
                        break;
                    case "ThreeDBevelBottomInset":
                        ok = before.ThreeDBevelBottomInset.HasValue &&
                            IsFinite(before.ThreeDBevelBottomInset.Value);
                        break;
                    case "ThreeDContourWidth":
                        ok = before.ThreeDContourWidth.HasValue &&
                            IsFinite(before.ThreeDContourWidth.Value);
                        break;
                    case "ThreeDFieldOfView":
                        ok = before.ThreeDFieldOfView.HasValue &&
                            IsFinite(before.ThreeDFieldOfView.Value);
                        break;
                    case "ThreeDLightingAngle":
                        ok = before.ThreeDLightingAngle.HasValue &&
                            IsFinite(before.ThreeDLightingAngle.Value);
                        break;
                    case "ThreeDZ":
                        ok = before.ThreeDZ.HasValue &&
                            IsFinite(before.ThreeDZ.Value);
                        break;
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
                    case "RichTextFormat":
                    {
                        string[] richParticles;
                        ok = PowerPointFidelity
                            .TryRichTextFormatDecode(
                                before.RichTextFormat,
                                out richParticles);
                        break;
                    }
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
                        // Dormant fill must be restorable
                        // even when following the master
                        // (db0907d27).
                        ok = before.BackgroundFillType ==
                                (int)Office.MsoFillType.msoFillBackground ||
                            (before.BackgroundFillType ==
                                (int)Office.MsoFillType.msoFillSolid &&
                             int.TryParse(before.BackgroundColorOle,
                                out ole));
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
            // Dormant particles before their activation field
            // (db0807d27), whatever order ChangedFields lists:
            // the old order wrote LineVisible=false and then
            // the dormant LineColorOle, which can re-activate
            // an invisible line. Fill mirrors the Font2 order
            // (db0707d27): type first, then dormant colour /
            // transparency, because Background() can reset
            // them while a transparency write does not
            // re-activate a background fill.
            var ordered = new List<string>();
            foreach (string field in new[]
                     { "FillType", "FillColorOle",
                       // Theme after RGB (db0907d27): the
                       // theme write re-links the colour,
                       // tint/brightness refine it; back
                       // colour likewise before its theme.
                       "FillForeThemeColor",
                       "FillForeTintAndShade",
                       "FillForeBrightness",
                       "FillBackColorOle",
                       "FillBackThemeColor",
                       "FillBackTintAndShade",
                       "FillBackBrightness",
                       "FillTransparency",
                       "LineColorOle", "LineWeight",
                       "LineBackColorOle", "LineDashStyle",
                       "LineStyle", "LineTransparency",
                       "LineBeginArrowStyle",
                       "LineBeginArrowLength",
                       "LineBeginArrowWidth",
                       "LineEndArrowStyle",
                       "LineEndArrowLength",
                       "LineEndArrowWidth",
                       "LineCap", "LineJoin",
                       "LineForeThemeColor",
                       "LineForeTintAndShade",
                       "LineForeBrightness",
                       "LineBackThemeColor",
                       "LineBackTintAndShade",
                       "LineBackBrightness",
                       // Effect dormant particles before
                       // their activation field (db0937d27):
                       // glow colour/transparency before
                       // radius, reflection particles before
                       // type.
                       "GlowColorOle", "GlowTransparency",
                       "GlowRadius",
                       "ReflectionSize",
                       "ReflectionTransparency",
                       "ReflectionOffset", "ReflectionBlur",
                       "ReflectionType", "SoftEdgeRadius",
                       // ThreeD particles before ThreeDVisible
                       // asserted last below.
                       "ThreeDBevelTopType",
                       "ThreeDBevelBottomType", "ThreeDDepth",
                       "ThreeDExtrusionColorOle",
                       "ThreeDContourColorOle",
                       "ThreeDPresetMaterial",
                       "ThreeDRotationX", "ThreeDRotationY",
                       "ThreeDRotationZ",
                       "ThreeDBevelTopDepth",
                       "ThreeDBevelTopInset",
                       "ThreeDBevelBottomDepth",
                       "ThreeDBevelBottomInset",
                       "ThreeDContourWidth",
                       "ThreeDExtrusionColorType",
                       "ThreeDPresetCamera",
                       "ThreeDPresetLighting",
                       "ThreeDPresetLightingDirection",
                       "ThreeDPresetExtrusionDirection",
                       "ThreeDProjectText",
                       "ThreeDPerspective",
                       "ThreeDFieldOfView",
                       "ThreeDLightingAngle", "ThreeDZ",
                       // Shadow preset first, then the
                       // particles it can reset (db0837d27);
                       // ShadowVisible asserted last below.
                       "ShadowType", "ShadowStyle",
                       "ShadowColorOle", "ShadowSize",
                       "ShadowBlur", "ShadowOffsetX",
                       "ShadowOffsetY", "ShadowTransparency",
                       "ShadowRotateWithShape" })
                if (changedFields.Contains(field) &&
                    !ordered.Contains(field))
                    ordered.Add(field);
            foreach (string field in changedFields)
                if (!ordered.Contains(field) &&
                    field != "LineVisible" &&
                    field != "ShadowVisible" &&
                    field != "ThreeDVisible" &&
                    field != "Visible")
                    ordered.Add(field);
            foreach (string field in new[]
                     { "LineVisible", "ShadowVisible",
                       "ThreeDVisible", "Visible" })
                if (changedFields.Contains(field))
                    ordered.Add(field);
            foreach (string field in ordered)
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
                    case "ShadowType":
                        shape.Shadow.Type =
                            (Office.MsoShadowType)before.ShadowType;
                        break;
                    case "ShadowStyle":
                        shape.Shadow.Style =
                            (Office.MsoShadowStyle)before.ShadowStyle;
                        break;
                    case "ShadowColorOle":
                        if (!string.IsNullOrEmpty(before.ShadowColorOle))
                            shape.Shadow.ForeColor.RGB =
                                int.Parse(before.ShadowColorOle);
                        break;
                    case "ShadowBlur":
                        shape.Shadow.Blur = (float)before.ShadowBlur;
                        break;
                    case "ShadowOffsetX":
                        shape.Shadow.OffsetX = (float)before.ShadowOffsetX.Value;
                        break;
                    case "ShadowOffsetY":
                        shape.Shadow.OffsetY = (float)before.ShadowOffsetY.Value;
                        break;
                    case "ShadowTransparency":
                        shape.Shadow.Transparency =
                            (float)before.ShadowTransparency;
                        break;
                    case "ShadowSize":
                        shape.Shadow.Size = (float)before.ShadowSize;
                        break;
                    case "ShadowRotateWithShape":
                        shape.Shadow.RotateWithShape =
                            TriStateOf(before.ShadowRotateWithShape);
                        break;
                    case "LineDashStyle":
                        shape.Line.DashStyle =
                            (Office.MsoLineDashStyle)before.LineDashStyle;
                        break;
                    case "LineStyle":
                        shape.Line.Style =
                            (Office.MsoLineStyle)before.LineStyle;
                        break;
                    case "LineBackColorOle":
                        if (!string.IsNullOrEmpty(before.LineBackColorOle))
                            shape.Line.BackColor.RGB =
                                int.Parse(before.LineBackColorOle);
                        break;
                    case "LineTransparency":
                        shape.Line.Transparency =
                            (float)before.LineTransparency;
                        break;
                    case "FillBackColorOle":
                        if (!string.IsNullOrEmpty(
                                before.FillBackColorOle))
                            shape.Fill.BackColor.RGB =
                                int.Parse(before.FillBackColorOle);
                        break;
                    case "FillForeThemeColor":
                        // 0 = not a theme colour; the RGB
                        // restore already landed it.
                        if (before.FillForeThemeColor > 0)
                            shape.Fill.ForeColor.ObjectThemeColor =
                                (Office.MsoThemeColorIndex)
                                    before.FillForeThemeColor;
                        break;
                    case "FillForeTintAndShade":
                        if (before.FillForeThemeColor > 0 &&
                            before.FillForeTintAndShade.HasValue)
                            shape.Fill.ForeColor.TintAndShade =
                                (float)before
                                    .FillForeTintAndShade.Value;
                        break;
                    case "FillForeBrightness":
                        if (before.FillForeThemeColor > 0 &&
                            before.FillForeBrightness.HasValue)
                            shape.Fill.ForeColor.Brightness =
                                (float)before
                                    .FillForeBrightness.Value;
                        break;
                    case "FillBackThemeColor":
                        if (before.FillBackThemeColor > 0)
                            shape.Fill.BackColor.ObjectThemeColor =
                                (Office.MsoThemeColorIndex)
                                    before.FillBackThemeColor;
                        break;
                    case "FillBackTintAndShade":
                        if (before.FillBackThemeColor > 0 &&
                            before.FillBackTintAndShade.HasValue)
                            shape.Fill.BackColor.TintAndShade =
                                (float)before
                                    .FillBackTintAndShade.Value;
                        break;
                    case "FillBackBrightness":
                        if (before.FillBackThemeColor > 0 &&
                            before.FillBackBrightness.HasValue)
                            shape.Fill.BackColor.Brightness =
                                (float)before
                                    .FillBackBrightness.Value;
                        break;
                    case "LineBeginArrowStyle":
                        shape.Line.BeginArrowheadStyle =
                            (Office.MsoArrowheadStyle)
                                before.LineBeginArrowStyle;
                        break;
                    case "LineBeginArrowLength":
                        shape.Line.BeginArrowheadLength =
                            (Office.MsoArrowheadLength)
                                before.LineBeginArrowLength;
                        break;
                    case "LineBeginArrowWidth":
                        shape.Line.BeginArrowheadWidth =
                            (Office.MsoArrowheadWidth)
                                before.LineBeginArrowWidth;
                        break;
                    case "LineEndArrowStyle":
                        shape.Line.EndArrowheadStyle =
                            (Office.MsoArrowheadStyle)
                                before.LineEndArrowStyle;
                        break;
                    case "LineEndArrowLength":
                        shape.Line.EndArrowheadLength =
                            (Office.MsoArrowheadLength)
                                before.LineEndArrowLength;
                        break;
                    case "LineEndArrowWidth":
                        shape.Line.EndArrowheadWidth =
                            (Office.MsoArrowheadWidth)
                                before.LineEndArrowWidth;
                        break;
                    case "ThreeDVisible":
                        shape.ThreeD.Visible =
                            TriStateOf(before.ThreeDVisible);
                        break;
                    case "ThreeDBevelTopType":
                        shape.ThreeD.BevelTopType =
                            (Office.MsoBevelType)
                                before.ThreeDBevelTopType;
                        break;
                    case "ThreeDBevelBottomType":
                        shape.ThreeD.BevelBottomType =
                            (Office.MsoBevelType)
                                before.ThreeDBevelBottomType;
                        break;
                    case "ThreeDDepth":
                        shape.ThreeD.Depth =
                            (float)before.ThreeDDepth.Value;
                        break;
                    case "ThreeDExtrusionColorOle":
                        if (!string.IsNullOrEmpty(
                                before.ThreeDExtrusionColorOle))
                            shape.ThreeD.ExtrusionColor.RGB =
                                int.Parse(
                                    before.ThreeDExtrusionColorOle);
                        break;
                    case "ThreeDContourColorOle":
                        if (!string.IsNullOrEmpty(
                                before.ThreeDContourColorOle))
                            shape.ThreeD.ContourColor.RGB =
                                int.Parse(
                                    before.ThreeDContourColorOle);
                        break;
                    case "ThreeDPresetMaterial":
                        shape.ThreeD.PresetMaterial =
                            (Office.MsoPresetMaterial)
                                before.ThreeDPresetMaterial;
                        break;
                    case "ThreeDRotationX":
                        shape.ThreeD.RotationX =
                            (float)before.ThreeDRotationX.Value;
                        break;
                    case "ThreeDRotationY":
                        shape.ThreeD.RotationY =
                            (float)before.ThreeDRotationY.Value;
                        break;
                    case "ThreeDRotationZ":
                        shape.ThreeD.RotationZ =
                            (float)before.ThreeDRotationZ.Value;
                        break;
                    case "LineCap":
                        ((dynamic)shape.Line).Cap =
                            (Office.MsoLineCapStyle)before.LineCap;
                        break;
                    case "LineJoin":
                        ((dynamic)shape.Line).Join =
                            (Office.MsoLineJoinStyle)before.LineJoin;
                        break;
                    case "GlowRadius":
                        shape.Glow.Radius =
                            (float)before.GlowRadius;
                        break;
                    case "GlowColorOle":
                        if (!string.IsNullOrEmpty(
                                before.GlowColorOle))
                            shape.Glow.Color.RGB =
                                int.Parse(before.GlowColorOle);
                        break;
                    case "GlowTransparency":
                        shape.Glow.Transparency =
                            (float)before.GlowTransparency;
                        break;
                    case "ReflectionType":
                        shape.Reflection.Type =
                            (Office.MsoReflectionType)
                                before.ReflectionType;
                        break;
                    case "ReflectionSize":
                        shape.Reflection.Size =
                            (float)before.ReflectionSize;
                        break;
                    case "ReflectionTransparency":
                        shape.Reflection.Transparency =
                            (float)before.ReflectionTransparency;
                        break;
                    case "ReflectionOffset":
                        shape.Reflection.Offset =
                            (float)before.ReflectionOffset.Value;
                        break;
                    case "ReflectionBlur":
                        shape.Reflection.Blur =
                            (float)before.ReflectionBlur;
                        break;
                    case "SoftEdgeRadius":
                        shape.SoftEdge.Radius =
                            (float)before.SoftEdgeRadius;
                        break;
                    case "LineForeThemeColor":
                        if (before.LineForeThemeColor > 0)
                            shape.Line.ForeColor.ObjectThemeColor =
                                (Office.MsoThemeColorIndex)
                                    before.LineForeThemeColor;
                        break;
                    case "LineForeTintAndShade":
                        if (before.LineForeThemeColor > 0 &&
                            before.LineForeTintAndShade.HasValue)
                            shape.Line.ForeColor.TintAndShade = (float)before
                                .LineForeTintAndShade.Value;
                        break;
                    case "LineForeBrightness":
                        if (before.LineForeThemeColor > 0 &&
                            before.LineForeBrightness.HasValue)
                            shape.Line.ForeColor.Brightness = (float)before
                                .LineForeBrightness.Value;
                        break;
                    case "LineBackThemeColor":
                        if (before.LineBackThemeColor > 0)
                            shape.Line.BackColor.ObjectThemeColor =
                                (Office.MsoThemeColorIndex)
                                    before.LineBackThemeColor;
                        break;
                    case "LineBackTintAndShade":
                        if (before.LineBackThemeColor > 0 &&
                            before.LineBackTintAndShade.HasValue)
                            shape.Line.BackColor.TintAndShade = (float)before
                                .LineBackTintAndShade.Value;
                        break;
                    case "LineBackBrightness":
                        if (before.LineBackThemeColor > 0 &&
                            before.LineBackBrightness.HasValue)
                            shape.Line.BackColor.Brightness = (float)before
                                .LineBackBrightness.Value;
                        break;
                    case "FontThemeColor":
                        if (before.FontThemeColor > 0)
                            shape.TextFrame.TextRange.Font.Color
                                .ObjectThemeColor =
                                (Office.MsoThemeColorIndex)
                                    before.FontThemeColor;
                        break;
                    case "FontTintAndShade":
                        if (before.FontThemeColor > 0 &&
                            before.FontTintAndShade.HasValue)
                            shape.TextFrame.TextRange.Font.Color
                                .TintAndShade = (float)before
                                .FontTintAndShade.Value;
                        break;
                    case "FontBrightness":
                        if (before.FontThemeColor > 0 &&
                            before.FontBrightness.HasValue)
                            shape.TextFrame.TextRange.Font.Color
                                .Brightness = (float)before
                                .FontBrightness.Value;
                        break;
                    case "TextOrientation":
                        shape.TextFrame.Orientation =
                            (Office.MsoTextOrientation)
                                before.TextOrientation;
                        break;
                    case "TextVerticalAnchor":
                        shape.TextFrame.VerticalAnchor =
                            (Office.MsoVerticalAnchor)
                                before.TextVerticalAnchor;
                        break;
                    case "TextWordWrap":
                        shape.TextFrame.WordWrap =
                            TriStateOf(before.TextWordWrap);
                        break;
                    case "TextColumnCount":
                        shape.TextFrame2.Column.Number =
                            before.TextColumnCount;
                        break;
                    case "TextColumnSpacing":
                        shape.TextFrame2.Column.Spacing =
                            (float)before.TextColumnSpacing;
                        break;
                    case "ShapeTitle":
                        shape.Title = before.ShapeTitle ?? "";
                        break;
                    case "ShapeDecorative":
                        ((dynamic)shape).Decorative =
                            TriStateOf(before.ShapeDecorative);
                        break;
                    case "ThreeDBevelTopDepth":
                        shape.ThreeD.BevelTopDepth =
                            (float)before.ThreeDBevelTopDepth.Value;
                        break;
                    case "ThreeDBevelTopInset":
                        shape.ThreeD.BevelTopInset =
                            (float)before.ThreeDBevelTopInset.Value;
                        break;
                    case "ThreeDBevelBottomDepth":
                        shape.ThreeD.BevelBottomDepth =
                            (float)before.ThreeDBevelBottomDepth.Value;
                        break;
                    case "ThreeDBevelBottomInset":
                        shape.ThreeD.BevelBottomInset =
                            (float)before.ThreeDBevelBottomInset.Value;
                        break;
                    case "ThreeDContourWidth":
                        shape.ThreeD.ContourWidth =
                            (float)before.ThreeDContourWidth.Value;
                        break;
                    case "ThreeDFieldOfView":
                        shape.ThreeD.FieldOfView =
                            (float)before.ThreeDFieldOfView.Value;
                        break;
                    case "ThreeDLightingAngle":
                        shape.ThreeD.LightAngle =
                            (float)before.ThreeDLightingAngle.Value;
                        break;
                    case "ThreeDZ":
                        shape.ThreeD.Z =
                            (float)before.ThreeDZ.Value;
                        break;
                    case "ThreeDExtrusionColorType":
                        shape.ThreeD.ExtrusionColorType =
                            (Office.MsoExtrusionColorType)before.ThreeDExtrusionColorType;
                        break;
                    case "ThreeDPresetCamera":
                        shape.ThreeD.SetPresetCamera(
                            (Office.MsoPresetCamera)before.ThreeDPresetCamera);
                        break;
                    case "ThreeDPresetLighting":
                        shape.ThreeD.PresetLighting =
                            (Office.MsoLightRigType)before.ThreeDPresetLighting;
                        break;
                    case "ThreeDPresetLightingDirection":
                        shape.ThreeD.PresetLightingDirection =
                            (Office.MsoPresetLightingDirection)before.ThreeDPresetLightingDirection;
                        break;
                    case "ThreeDPresetExtrusionDirection":
                        shape.ThreeD.SetExtrusionDirection(
                            (Office.MsoPresetExtrusionDirection)before.ThreeDPresetExtrusionDirection);
                        break;
                    case "ThreeDProjectText":
                        shape.ThreeD.ProjectText =
                            TriStateOf(before.ThreeDProjectText);
                        break;
                    case "ThreeDPerspective":
                        shape.ThreeD.Perspective =
                            TriStateOf(before.ThreeDPerspective);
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
                            // Dormant colour (db0837d27): under
                            // a background fill the colour is
                            // parked state; Solid() here
                            // re-activated the fill Reject was
                            // removing. Legacy entries (unknown
                            // FillType) keep the old behaviour.
                            if (before.FillType !=
                                    (int)Office.MsoFillType
                                        .msoFillBackground)
                                shape.Fill.Solid();
                        }
                        break;
                    case "FillTransparency":
                        // Dormant transparency (db0807d27):
                        // 0 under a background fill is the
                        // none/default state; writing it back
                        // risks re-activating the fill (Font2
                        // parity, db0707d27). Read-back proves it.
                        if (PowerPointFidelity
                                .DormantParticleShouldWrite(
                                    before.FillType !=
                                        (int)Office.MsoFillType
                                            .msoFillBackground,
                                    before.FillTransparency))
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
                    case "RichTextFormat":
                        // The rich particles themselves
                        // (db0807d27): this case never existed,
                        // so RestoreTextFormat only compared the
                        // re-capture and failed every flattened
                        // restore without writing anything back.
                        // RestoreRichTextFormat verifies by
                        // re-capture (legacy-aware); a false
                        // result surfaces in the caller's
                        // read-back of every changed field.
                        RestoreRichTextFormat(shape,
                            before.RichTextFormat);
                        break;
                }
            }
            // Activation re-asserted last (db0807d27): a
            // colour/weight-only restore on a shape whose
            // before line was invisible must not leave the
            // dormant write
            // having re-activated it, even when the activation
            // field itself was not in ChangedFields.
            if (before.ShadowVisible == 0 &&
                !changedFields.Contains("ShadowVisible") &&
                (changedFields.Contains("ShadowType") ||
                 changedFields.Contains("ShadowColorOle")))
                shape.Shadow.Visible =
                    Office.MsoTriState.msoFalse;
            if (before.LineVisible == 0 &&
                !changedFields.Contains("LineVisible") &&
                (changedFields.Contains("LineColorOle") ||
                 changedFields.Contains("LineWeight") ||
                 changedFields.Contains("LineBackColorOle") ||
                 changedFields.Contains("LineDashStyle") ||
                 changedFields.Contains("LineStyle") ||
                 changedFields.Contains("LineTransparency")))
                shape.Line.Visible =
                    Office.MsoTriState.msoFalse;
        }

        /// <summary>Format guard for text-kind reverts: the script
        /// design fields must still be at their before or expected
        /// after values (see PowerPointFidelity.TextFormatGuardAllows).</summary>
        private static bool TextFormatGuardAllows(Ppt.Shape target,
            JournalSnapshot snapshot, out string error)
        {
            error = null;
            if (snapshot.ChangedFields == null ||
                snapshot.ChangedFields.Count == 0) return true;
            var live = CaptureShapeState(target);
            if (PowerPointFidelity.TextFormatGuardAllows(live,
                    snapshot.ShapeBefore, snapshot.ShapeAfter,
                    snapshot.ChangedFields)) return true;
            error = "The text format has changed since OMNIX applied " +
                "this change; not reverting.";
            return false;
        }

        private static bool RestoreTextFormat(Ppt.Shape target,
            JournalSnapshot snapshot)
        {
            if (snapshot.ChangedFields == null ||
                snapshot.ChangedFields.Count == 0 ||
                snapshot.ShapeBefore == null) return true;
            if (ValidateRestoreShapeFields(snapshot.ShapeBefore,
                    snapshot.ChangedFields) != null) return false;
            RestoreShapeFields(target, snapshot.ShapeBefore,
                snapshot.ChangedFields);
            // Read back EVERY changed field (db0807d27):
            // only the rich particles were verified, so a
            // normalized-away alignment/font/direction still
            // claimed a faithful restore. ShapeFieldEquals is
            // legacy-aware for RichTextFormat.
            var restored = CaptureShapeState(target);
            foreach (string field in snapshot.ChangedFields)
                if (!PowerPointFidelity.ShapeFieldEquals(
                        restored, snapshot.ShapeBefore, field))
                    return false;
            return true;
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
            if (entry == null || !entry.CanRevert("PowerPoint") ||
                snapshot == null || snapshot.Truncated ||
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
                        if (snapshot.AfterText == null ||
                            !PowerPointFidelity.SameText(
                                shape.TextFrame.TextRange.Text,
                                snapshot.AfterText))
                        {
                            error = "The speaker notes have changed since OMNIX applied them; not reverting.";
                            return false;
                        }
                        if (!TextFormatGuardAllows(shape, snapshot,
                                out error)) return false;
                        shape.TextFrame.TextRange.Text = snapshot.BeforeText ?? "";
                        if (!RestoreTextFormat(shape, snapshot))
                        {
                            error = "Journal revert read-back verification failed for the notes format; inspect the notes before retrying.";
                            return false;
                        }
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
                        if (snapshot.AfterText == null ||
                            !PowerPointFidelity.SameText(range.Text,
                                snapshot.AfterText))
                        {
                            error = "The shape text has changed since OMNIX applied it; not reverting.";
                            return false;
                        }
                        Ppt.Shape target = snapshot.TableRow > 0 &&
                            snapshot.TableColumn > 0
                            ? shape.Table.Cell(snapshot.TableRow,
                                snapshot.TableColumn).Shape
                            : shape;
                        if (!TextFormatGuardAllows(target, snapshot,
                                out error)) return false;
                        range.Text = snapshot.BeforeText ?? "";
                        if (!RestoreTextFormat(target, snapshot))
                        {
                            error = "Journal revert read-back verification failed for the shape format; inspect the shape before retrying.";
                            return false;
                        }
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
                        // No stable id = no proof this slide is the
                        // inserted one; a title match can delete a
                        // same-titled slide the user made.
                        if (snapshot.SlideId == 0)
                        {
                            error = "This entry has no stable slide id; delete the inserted slide manually.";
                            return false;
                        }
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
                        // Empty hash (legacy/partial) refuses: it
                        // used to skip the guard and delete anyway.
                        if (string.IsNullOrEmpty(snapshot.PptCreatedContentHash) ||
                            !string.Equals(
                                CreatedSlideContentHash(match),
                                snapshot.PptCreatedContentHash,
                                StringComparison.Ordinal))
                        {
                            error = "The inserted slide has been edited since OMNIX created it; not deleting it.";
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
                    case JournalRevertKind.PowerPointSlideMove:
                    {
                        var slide = ResolveSnapshotSlide(snapshot);
                        if (slide == null)
                        {
                            error = "The moved slide was not found (it may already be deleted).";
                            return false;
                        }
                        // Guard: still at the after index (move
                        // landed) or the before index (never landed);
                        // anywhere else is a later user move.
                        if (slide.SlideIndex != snapshot.SlideMoveToIndex &&
                            slide.SlideIndex != snapshot.SlideIndex)
                        {
                            error = "The slide has been moved since OMNIX applied this change; not reverting.";
                            return false;
                        }
                        int to = Math.Max(1, Math.Min(
                            snapshot.SlideIndex, pres.Slides.Count));
                        if (slide.SlideIndex != to)
                            slide.MoveTo(to);
                        if (slide.SlideIndex != to)
                        {
                            error = "Journal revert read-back verification failed; inspect the slide order before retrying.";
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
                                snapshot.TableBefore,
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
                        // Text-only rebuild preflight: a legacy entry
                        // deleting a text row/column (or any merged
                        // span) cannot be rebuilt faithfully from
                        // cell texts; refuse before mutating.
                        if (PowerPointFidelity.TableRebuildUnrestorable(
                                before, snapshot.CapabilityId,
                                snapshot.TableRow,
                                snapshot.TableColumn) ||
                            ((snapshot.CapabilityId ==
                                  "table.delete_row" ||
                              snapshot.CapabilityId ==
                                  "table.delete_column") &&
                             TableHasMergedCells(shape)))
                        {
                            error = "The deleted table row/column carried content or merged cells that a text-only rebuild cannot restore; not reverting.";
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
                                    liveSize, before, snapshot.SlideAfter,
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
                                before, snapshot.SlideAfter,
                                snapshot.ChangedFields))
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
                        // Layout revert preflight: reassigning the
                        // layout can drop content placeholders the
                        // restored layout lacks, and a same-named
                        // layout in a DIFFERENT master (design
                        // changed since) is not the captured one.
                        // Refuse before mutating (legacy entries
                        // included).
                        if (snapshot.ChangedFields.Contains(
                                "LayoutName") ||
                            snapshot.ChangedFields.Contains(
                                "LayoutIndex"))
                        {
                            if (!string.IsNullOrEmpty(
                                    before.DesignName) &&
                                !string.Equals(live.DesignName,
                                    before.DesignName,
                                    StringComparison.Ordinal))
                            {
                                error = "The slide master/design has changed since OMNIX applied this layout; not reverting.";
                                return false;
                            }
                            if (LayoutPlaceholderUnrestorable(slide))
                            {
                                error = "Slide placeholders carry content a layout change could drop and Reject cannot recreate; not reverting.";
                                return false;
                            }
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
                                    {
                                        // Dormant fill first
                                        // (db0907d27): write the
                                        // parked fill back while
                                        // not following, then
                                        // re-follow the master;
                                        // the old code left the
                                        // OMNIX colour parked.
                                        slide.FollowMasterBackground =
                                            Office.MsoTriState.msoFalse;
                                        if (before.BackgroundFillType ==
                                                (int)Office.MsoFillType
                                                    .msoFillBackground)
                                            slide.Background.Fill
                                                .Background();
                                        else if (!string.IsNullOrEmpty(
                                                before.BackgroundColorOle))
                                        {
                                            slide.Background.Fill
                                                .ForeColor.RGB =
                                                int.Parse(before
                                                    .BackgroundColorOle);
                                            slide.Background.Fill
                                                .Solid();
                                        }
                                        slide.FollowMasterBackground =
                                            Office.MsoTriState.msoTrue;
                                    }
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
                        if (string.IsNullOrEmpty(snapshot.PptCreatedContentHash) ||
                            !string.Equals(
                                CreatedShapeContentHash(shape),
                                snapshot.PptCreatedContentHash,
                                StringComparison.Ordinal))
                        {
                            error = "The created shape has been edited since OMNIX created it; not deleting it.";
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
            var textSnapshot = string.Equals(_pendingTextArgs,
                    argumentsJson, StringComparison.Ordinal)
                ? _pendingTextSnapshot : null;
            _pendingTextSnapshot = null;
            _pendingTextArgs = null;
            // Slide ids before apply: the new slide is identified by
            // id DIFF, so stamping in finally (partial apply) can
            // never stamp a pre-existing slide at the target index
            // for deletion.
            var slideIdsBefore = new HashSet<int>();
            if (newSlideSnapshot != null)
            {
                try
                {
                    var pres = CapabilityArgs.ActivePresentation(_app);
                    if (pres != null)
                        foreach (Ppt.Slide slide in pres.Slides)
                        {
                            int id = SafeSlideId(slide);
                            if (id != 0) slideIdsBefore.Add(id);
                        }
                }
                catch { }
            }
            try { _app.StartNewUndoEntry(); } catch { }
            try
            {
                PowerPointCapabilityEngine.Apply(_app, argumentsJson);
            }
            finally
            {
                // Stamp identity even when Apply threw part-way: the
                // partial journal entry must still be able to revert
                // exactly the slide/shape that was created.
                StampPendingSnapshots(newSlideSnapshot,
                    createdShapeSnapshot, alignSnapshot, slideIdsBefore);
                StampTextRichFormat(textSnapshot);
            }
        }

        private void StampPendingSnapshots(
            JournalSnapshot newSlideSnapshot,
            JournalSnapshot createdShapeSnapshot,
            JournalSnapshot alignSnapshot,
            HashSet<int> slideIdsBefore)
        {
            // Stamp the inserted slide's stable id into the previewed
            // journal snapshot (slide.add only; see field comment).
            try
            {
                if (newSlideSnapshot != null)
                {
                    var pres = CapabilityArgs.ActivePresentation(_app);
                    Ppt.Slide created = null;
                    int createdCount = 0;
                    if (pres != null)
                        foreach (Ppt.Slide slide in pres.Slides)
                        {
                            int id = SafeSlideId(slide);
                            if (id != 0 && !slideIdsBefore.Contains(id))
                            {
                                created = slide;
                                createdCount++;
                            }
                        }
                    if (createdCount == 1 && created != null)
                    {
                        newSlideSnapshot.SlideId = SafeSlideId(created);
                        newSlideSnapshot.SlideIndex = created.SlideIndex;
                        newSlideSnapshot.PptCreatedContentHash =
                            CreatedSlideContentHash(created);
                        if (newSlideSnapshot.PptCreatedContentHash ==
                                null)
                            newSlideSnapshot.Truncated = true;
                    }
                    else newSlideSnapshot.Truncated = true;
                }
            }
            catch
            {
                if (newSlideSnapshot != null)
                    newSlideSnapshot.Truncated = true;
            }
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
                                {
                                    createdShapeSnapshot.ShapeName =
                                        shape.Name;
                                    createdShapeSnapshot
                                        .PptCreatedContentHash =
                                        CreatedShapeContentHash(shape);
                                }
                            if (createdShapeSnapshot
                                    .PptCreatedContentHash == null)
                                createdShapeSnapshot.Truncated = true;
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


        /// <summary>Stamp the live rich after-format into a text
        /// snapshot post-apply (db0537d27), so the revert guard
        /// compares against exactly what apply left behind.</summary>
        private void StampTextRichFormat(JournalSnapshot snapshot)
        {
            try
            {
                if (snapshot == null || snapshot.ShapeAfter == null ||
                    snapshot.ChangedFields == null ||
                    !snapshot.ChangedFields.Contains(
                        "RichTextFormat")) return;
                var slide = ResolveSnapshotSlide(snapshot);
                if (slide == null) return;
                Ppt.Shape target = null;
                if (snapshot.Kind ==
                        JournalRevertKind.PowerPointNotesText)
                    target = GetNotesBodyShape(slide);
                else
                {
                    var shape = ResolveSnapshotShape(slide, snapshot);
                    if (shape != null)
                        target = snapshot.TableRow > 0 &&
                                snapshot.TableColumn > 0
                            ? shape.Table.Cell(snapshot.TableRow,
                                snapshot.TableColumn).Shape
                            : shape;
                }
                if (target != null)
                    snapshot.ShapeAfter.RichTextFormat =
                        CaptureRichTextFormat(target);
            }
            catch { /* unstamped guard stays fail-closed */ }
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
                    // Keep the snapshot pending so ApplyWrite can
                    // stamp the live rich after-format (db0607d27);
                    // without it ShapeAfter.RichTextFormat stayed
                    // the null sentinel and Reject always refused
                    // when apply flattened rich format.
                    var notesSnapshot = NotesSnapshot(slide, notes);
                    _pendingTextSnapshot = notesSnapshot;
                    _pendingTextArgs = argumentsJson;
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
                        JournalSnapshot = notesSnapshot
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
                    JournalSnapshot stampedSlide = null;
                    if (_pendingNewSlideSnapshot != null &&
                        string.Equals(_pendingNewSlideArgs, argumentsJson,
                            StringComparison.Ordinal))
                    {
                        _pendingNewSlideSnapshot.SlideId = SafeSlideId(slide);
                        _pendingNewSlideSnapshot.SlideIndex = slide.SlideIndex;
                        stampedSlide = _pendingNewSlideSnapshot;
                    }
                    _pendingNewSlideSnapshot = null;
                    _pendingNewSlideArgs = null;
                    try
                    {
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
                    }
                    finally
                    {
                        // Content hash of the ACTUAL state, stamped
                        // even when a placeholder/design/read-back
                        // step threw part-way: hashless, the partial
                        // entry's Reject deleted the slide unguarded.
                        if (stampedSlide != null)
                        {
                            stampedSlide.PptCreatedContentHash =
                                CreatedSlideContentHash(slide);
                            if (stampedSlide.PptCreatedContentHash ==
                                    null)
                                stampedSlide.Truncated = true;
                        }
                    }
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
                    var notesTextSnapshot = pendingMatches
                        ? _pendingTextSnapshot : null;
                    _pendingTextSnapshot = null;
                    _pendingTextArgs = null;
                    try
                    {
                    var noteShape = GetNotesBodyShape(slide);
                    if (noteShape == null || noteShape.TextFrame == null)
                        throw new OmnixException(ErrorCode.CORE_ERROR,
                            "Speaker-notes placeholder is unavailable on this slide.", toolName,
                            "Use a presentation/slide layout with a standard notes body placeholder.");
                    noteShape.TextFrame.TextRange.Text = notes;
                    PowerPointMasterCom.ApplyScriptTextDesign(noteShape, notes);
                    if (!PowerPointFidelity.SameText(
                            noteShape.TextFrame.TextRange.Text, notes))
                        throw new InvalidOperationException(
                            "Speaker-notes read-back verification failed; inspect the notes before retrying.");
                    }
                    finally
                    {
                        StampTextRichFormat(notesTextSnapshot);
                    }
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

        /// <summary>Content fingerprint of one shape: identity,
        /// geometry and text. Reject of a created shape/slide
        /// deletes by stable id; this hash is the after-state
        /// guard proving nothing was edited since creation.
        /// Null when unreadable (guard then refuses).</summary>
        private static string CreatedShapeContentHash(Ppt.Shape shape)
        {
            try
            {
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                var sb = new StringBuilder();
                if (!AppendShapeFingerprint(sb, shape, inv))
                    return null;
                return HashFingerprint(sb.ToString());
            }
            catch { return null; }
        }

        // Slide-identity sub-reads that can throw (theme/none
        // background colour, missing layout) record a stable
        // marker instead of nulling the whole slide hash.
        /// <summary>Length-prefixed tag fingerprint
        /// (db1037d27): joining name=value with commas let
        /// {a="b,c=d"} collide with {a="b",c="d"}, so a tag
        /// edit kept the created slide/shape hash.</summary>
        private static string TagsFingerprint(Ppt.Tags tags,
            System.Globalization.CultureInfo inv)
        {
            var sb = new StringBuilder();
            sb.Append(tags.Count.ToString(inv));
            for (int i = 1; i <= tags.Count; i++)
            {
                string name = tags.Name(i) ?? "";
                string value = tags.Value(i) ?? "";
                sb.Append('|')
                  .Append(name.Length.ToString(inv))
                  .Append(':').Append(name)
                  .Append('=')
                  .Append(value.Length.ToString(inv))
                  .Append(':').Append(value);
            }
            return sb.ToString();
        }

        private static string SlideHashText(Func<string> read)
        {
            try { return read() ?? ""; }
            catch { return "na"; }
        }

        private static void AppendEffectFingerprints(
            StringBuilder sb, Ppt.Sequence sequence,
            System.Globalization.CultureInfo inv)
        {
            foreach (Ppt.Effect effect in sequence)
                sb.Append("effect|")
                  .Append(((int)effect.EffectType).ToString(inv))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      effect.Shape.Id.ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)effect.Timing.TriggerType)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      effect.Timing.Duration.ToString("F2", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      effect.Timing.TriggerDelayTime
                          .ToString("F2", inv)))
                  .Append('\n');
        }

        private static string CreatedSlideContentHash(Ppt.Slide slide)
        {
            try
            {
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                var sb = new StringBuilder();
                foreach (Ppt.Shape shape in slide.Shapes)
                    if (!AppendShapeFingerprint(sb, shape, inv))
                        return null;
                // Speaker notes live off slide.Shapes: user notes
                // written after creation were deleted unguarded.
                var notes = GetNotesBodyShape(slide);
                string notesText = "";
                if (notes != null && notes.HasTextFrame ==
                        Office.MsoTriState.msoTrue &&
                    notes.TextFrame.HasText ==
                        Office.MsoTriState.msoTrue)
                    notesText = notes.TextFrame.TextRange.Text ?? "";
                sb.Append("notes|").Append(
                    notesText.Length.ToString(inv)).Append(':')
                  .Append(notesText).Append('\n');
                // Notes run/paragraph formatting (db0507d27):
                // only the notes text was signed, so bolding,
                // highlighting or realigning notes after
                // creation kept the hash and Reject deleted
                // the slide. Incomplete coverage fails closed.
                if (notes != null && notesText.Length > 0 &&
                    !AppendTextRunsFingerprint(sb, notes,
                        notes.TextFrame.TextRange, notesText,
                        inv, "notesrun|"))
                    return null;
                // Other notes-page shapes (header/footer/date/
                // number placeholders, added text boxes) were
                // unhashed (db0207d27). The slide-image
                // placeholder is skipped: it mirrors the slide.
                try
                {
                    foreach (Ppt.Shape noteShape in
                        slide.NotesPage.Shapes)
                    {
                        bool slideImage = false;
                        try
                        {
                            slideImage = noteShape
                                .PlaceholderFormat.Type ==
                                Ppt.PpPlaceholderType
                                    .ppPlaceholderPicture;
                        }
                        catch { }
                        if (slideImage) continue;
                        string noteText = SlideHashText(() =>
                            noteShape.HasTextFrame ==
                                Office.MsoTriState.msoTrue &&
                            noteShape.TextFrame.HasText ==
                                Office.MsoTriState.msoTrue
                                ? noteShape.TextFrame.TextRange
                                    .Text ?? "" : "");
                        sb.Append("notesshape|")
                          .Append(noteShape.Name ?? "")
                          .Append('|')
                          .Append(noteText.Length.ToString(inv))
                          .Append(':').Append(noteText)
                          .Append('|')
                          .Append(noteShape.Left
                              .ToString("F2", inv)).Append(',')
                          .Append(noteShape.Top
                              .ToString("F2", inv)).Append(',')
                          .Append(noteShape.Width
                              .ToString("F2", inv)).Append(',')
                          .Append(noteShape.Height
                              .ToString("F2", inv))
                          .Append('\n');
                        // Notes-page shape run formatting
                        // (db0507d27): text/geometry only, so
                        // restyling a notes header/footer/date
                        // placeholder kept the hash.
                        if (noteText.Length > 0 &&
                            noteShape.HasTextFrame ==
                                Office.MsoTriState.msoTrue &&
                            !AppendTextRunsFingerprint(sb,
                                noteShape,
                                noteShape.TextFrame.TextRange,
                                noteText, inv, "notesshaperun|"))
                            return null;
                    }
                }
                catch { sb.Append("notesshape|na\n"); }
                // Slide identity beyond shapes/notes: changing
                // layout/design/background, hiding the slide,
                // adding a transition or footer after creation
                // kept the old hash and Reject deleted it.
                // Sub-reads that can throw on theme/none fills
                // record a stable marker, never null the hash.
                sb.Append("slide|")
                  // Slide order is a user edit too (db0307d27):
                  // moving the created slide kept the hash and
                  // Reject deleted it from its new position.
                  .Append(slide.SlideIndex.ToString(inv))
                  .Append('|')
                  // Layout kind, background back colour and
                  // transparency were unhashed (db0337d27).
                  .Append(SlideHashText(() =>
                      ((int)slide.Layout).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      slide.Background.Fill.BackColor.RGB
                          .ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      slide.Background.Fill.Transparency
                          .ToString("F3", inv)))
                  .Append('|')
                  .Append(SlideHashText(
                      () => slide.CustomLayout.Name)).Append('|')
                  .Append(SlideHashText(
                      () => slide.Design.Name)).Append('|')
                  .Append((int)slide.FollowMasterBackground)
                  .Append('|')
                  .Append((int)slide.DisplayMasterShapes)
                  .Append('|')
                  .Append((int)slide.Background.Fill.Type)
                  .Append('|')
                  .Append(SlideHashText(() => slide.Background
                      .Fill.ForeColor.RGB.ToString(inv)))
                  .Append('|')
                  .Append((int)slide.SlideShowTransition.Hidden)
                  .Append('|')
                  .Append((int)slide.SlideShowTransition
                      .EntryEffect).Append('|')
                  .Append(slide.SlideShowTransition.Duration
                      .ToString("0.00", inv)).Append('|')
                  .Append((int)slide.SlideShowTransition
                      .AdvanceOnTime).Append('|')
                  .Append(slide.SlideShowTransition.AdvanceTime
                      .ToString("0.00", inv)).Append('|')
                  .Append((int)slide.HeadersFooters.Footer
                      .Visible).Append('|')
                  .Append(SlideHashText(() => slide.HeadersFooters
                      .Footer.Text)).Append('|')
                  .Append((int)slide.HeadersFooters.SlideNumber
                      .Visible).Append('|')
                  .Append((int)slide.HeadersFooters.DateAndTime
                      .Visible).Append('|')
                  .Append(SlideHashText(() => slide.HeadersFooters
                      .DateAndTime.Text)).Append('|')
                  // Comments/animation added after creation were
                  // deleted unguarded with the slide.
                  .Append(SlideHashText(() =>
                      slide.Comments.Count.ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() => slide.TimeLine
                      .MainSequence.Count.ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() => slide.TimeLine
                      .InteractiveSequences.Count.ToString(inv)))
                  .Append('|')
                  // AdvanceOnClick + slide name were unhashed:
                  // toggling/renaming kept the old hash.
                  .Append((int)slide.SlideShowTransition
                      .AdvanceOnClick).Append('|')
                  .Append(slide.Name ?? "").Append('|')
                  // Transition speed/sound and date-time format
                  // were unhashed (db0207d27).
                  .Append(SlideHashText(() =>
                      ((int)slide.SlideShowTransition.Speed)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      slide.SlideShowTransition.SoundEffect
                          .Name)).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)slide.HeadersFooters.DateAndTime
                          .UseFormat).ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)slide.HeadersFooters.DateAndTime
                          .Format).ToString(inv)))
                  .Append('\n');
                // Slide tags and colour-scheme overrides are
                // user/add-in state Reject deleted unguarded.
                sb.Append("slidetags|").Append(SlideHashText(() =>
                    TagsFingerprint(slide.Tags, inv)))
                  .Append('\n');
                sb.Append("colorscheme|");
                for (int slot = 1; slot <= 8; slot++)
                {
                    int captured = slot;
                    sb.Append(SlideHashText(() =>
                        slide.ColorScheme[
                            (Ppt.PpColorSchemeIndex)captured]
                            .RGB.ToString(inv))).Append(',');
                }
                sb.Append('\n');
                // Counts only: editing a comment's text or an
                // effect's type/duration/trigger kept the hash
                // and Reject deleted the edited slide. Hash
                // each item; enumeration failure nulls the
                // whole hash via the outer catch (fail closed,
                // never "na" on both sides).
                foreach (Ppt.Comment comment in slide.Comments)
                    sb.Append("comment|")
                      .Append(comment.Author ?? "").Append('|')
                      .Append(SlideHashText(
                          () => comment.AuthorInitials)).Append('|')
                      .Append(SlideHashText(() =>
                          comment.DateTime.ToString(inv)))
                      .Append('|')
                      .Append(comment.Left.ToString("F2", inv))
                      .Append(',')
                      .Append(comment.Top.ToString("F2", inv))
                      .Append('|')
                      .Append((comment.Text ?? "").Length
                          .ToString(inv)).Append(':')
                      .Append(comment.Text ?? "").Append('\n');
                AppendEffectFingerprints(sb,
                    slide.TimeLine.MainSequence, inv);
                foreach (Ppt.Sequence sequence in
                    slide.TimeLine.InteractiveSequences)
                    AppendEffectFingerprints(sb, sequence, inv);
                // Design identity was name-only: retheming the
                // same-named design (theme colours/fonts edited
                // in Slide Master, or a same-name design from
                // another deck) kept the old hash and Reject
                // deleted the rethemed slide. Fingerprint the
                // master's theme: 12 scheme colours, major/minor
                // fonts per script, master background + shape
                // count. Sub-reads record "na" on failure.
                sb.Append("design|")
                  .Append(SlideHashText(() =>
                      slide.Design.SlideMaster.Theme
                          .ThemeColorScheme.Count.ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      slide.Design.SlideMaster.Theme
                          .ThemeFontScheme.MajorFont.Item(
                              Office.MsoFontLanguageIndex
                                  .msoThemeLatin).Name)).Append('|');
                for (int slot = 1; slot <= 12; slot++)
                {
                    int captured = slot;
                    sb.Append(SlideHashText(() =>
                        slide.Design.SlideMaster.Theme
                            .ThemeColorScheme.Colors(
                                (Office.MsoThemeColorSchemeIndex)captured)
                            .RGB.ToString(inv))).Append(',');
                }
                sb.Append('|');
                foreach (var language in new[]
                    { Office.MsoFontLanguageIndex.msoThemeLatin,
                      Office.MsoFontLanguageIndex
                          .msoThemeComplexScript,
                      Office.MsoFontLanguageIndex
                          .msoThemeEastAsian })
                {
                    var captured = language;
                    sb.Append(SlideHashText(() =>
                        slide.Design.SlideMaster.Theme
                            .ThemeFontScheme.MajorFont
                            .Item(captured).Name)).Append(',')
                      .Append(SlideHashText(() =>
                        slide.Design.SlideMaster.Theme
                            .ThemeFontScheme.MinorFont
                            .Item(captured).Name)).Append(',');
                }
                sb.Append('|')
                  .Append(SlideHashText(() =>
                      ((int)slide.Design.SlideMaster.Background
                          .Fill.Type).ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      slide.Design.SlideMaster.Background.Fill
                          .ForeColor.RGB.ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      slide.Design.SlideMaster.Shapes.Count
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      slide.Design.SlideMaster.CustomLayouts.Count
                          .ToString(inv)))
                  .Append('\n');
                return HashFingerprint(sb.ToString());
            }
            catch { return null; }
        }

        /// <summary>False when the shape carries content this
        /// fingerprint cannot faithfully cover (chart data, picture
        /// image/crop, media, SmartArt/OLE, unreadable table cell):
        /// the hash is then null and Reject stays evidence-only,
        /// instead of deleting user edits the hash never saw.
        /// Table cell text and group members are fingerprinted.</summary>
        private static bool AppendShapeFingerprint(
            StringBuilder sb, Ppt.Shape shape,
            System.Globalization.CultureInfo inv)
        {
            // SmartArt/OLE/ink/canvas carry content (diagram
            // nodes, embedded objects, ink strokes, canvas
            // members) this fingerprint cannot see: the summary
            // above claimed them fail-closed, the check never
            // named them, so Reject deleted user edits to them.
            if (shape.HasChart == Office.MsoTriState.msoTrue ||
                shape.Type == Office.MsoShapeType.msoChart ||
                shape.Type == Office.MsoShapeType.msoPicture ||
                shape.Type == Office.MsoShapeType.msoLinkedPicture ||
                shape.Type == Office.MsoShapeType.msoMedia ||
                shape.Type == Office.MsoShapeType.msoSmartArt ||
                shape.Type == Office.MsoShapeType.msoEmbeddedOLEObject ||
                shape.Type == Office.MsoShapeType.msoLinkedOLEObject ||
                shape.Type == Office.MsoShapeType.msoOLEControlObject ||
                shape.Type == Office.MsoShapeType.msoInk ||
                shape.Type == Office.MsoShapeType.msoInkComment ||
                shape.Type == Office.MsoShapeType.msoCanvas)
                return false;
            // A placeholder's own Type stays msoPlaceholder while
            // it holds a picture/chart/media the user can swap.
            if (shape.Type == Office.MsoShapeType.msoPlaceholder)
            {
                try
                {
                    var contained = shape.PlaceholderFormat
                        .ContainedType;
                    if (contained ==
                            Office.MsoShapeType.msoPicture ||
                        contained ==
                            Office.MsoShapeType.msoLinkedPicture ||
                        contained == Office.MsoShapeType.msoMedia ||
                        contained == Office.MsoShapeType.msoChart ||
                        contained ==
                            Office.MsoShapeType.msoSmartArt)
                        return false;
                }
                catch { return false; }
            }
            sb.Append(SafeShapeId(shape)).Append('|')
              .Append(shape.Name ?? "").Append('|')
              .Append(((int)shape.Type).ToString(inv)).Append('|')
              .Append(shape.Left.ToString("F2", inv)).Append(',')
              .Append(shape.Top.ToString("F2", inv)).Append(',')
              .Append(shape.Width.ToString("F2", inv)).Append(',')
              .Append(shape.Height.ToString("F2", inv)).Append('|')
              // Rotation, alt text and fill/line are user edits
              // too: recolouring or rotating a created shape was
              // invisible to the hash and deleted by Reject.
              .Append(shape.Rotation.ToString("F2", inv))
              .Append('|');
            string altText = shape.AlternativeText ?? "";
            sb.Append("alt|").Append(altText.Length.ToString(inv))
              .Append(':').Append(altText).Append('\n');
            // Visibility/flip/shadow/autoshape-type are user
            // edits (several are OMNIX's own capabilities):
            // hiding, flipping or rectangle->star kept the old
            // hash and Reject deleted the edited shape.
            sb.Append("shapeflags|")
              .Append(((int)shape.Visible).ToString(inv))
              .Append('|')
              .Append(((int)shape.HorizontalFlip).ToString(inv))
              .Append('|')
              .Append(((int)shape.VerticalFlip).ToString(inv))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.AutoShapeType).ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.Shadow.Visible).ToString(inv)))
              .Append('\n');
            // Title/decorative/lock-aspect/placeholder kind,
            // tags, connector endpoints and shadow/glow/
            // reflection/soft-edge effects were unhashed
            // (db0207d27).
            sb.Append("shapeextra|")
              .Append(SlideHashText(() => shape.Title))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)((dynamic)shape).Decorative).ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.LockAspectRatio).ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.PlaceholderFormat.Type)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  TagsFingerprint(shape.Tags, inv)))
              .Append('|')
              // Connector type/connected state were unhashed
              // (db1037d27): straight->elbow kept the hash.
              .Append(SlideHashText(() =>
                  ((int)shape.ConnectorFormat.Type)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ConnectorFormat.BeginConnected)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ConnectorFormat.EndConnected)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ConnectorFormat.BeginConnectedShape.Id
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ConnectorFormat.BeginConnectionSite
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ConnectorFormat.EndConnectedShape.Id
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ConnectorFormat.EndConnectionSite
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.Shadow.Type).ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Shadow.Blur.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Shadow.OffsetX.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Shadow.OffsetY.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Shadow.Transparency.ToString("F3", inv)))
              .Append('|')
              // Shadow colour/size/rotate/style were
              // unhashed (db0807d27): recolouring or
              // resizing a created shape's shadow kept the
              // slide hash and Reject deleted the edit.
              .Append(SlideHashText(() =>
                  shape.Shadow.ForeColor.RGB.ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Shadow.Size.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.Shadow.RotateWithShape)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.Shadow.Style).ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Glow.Radius.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Glow.Transparency.ToString("F3", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Glow.Color.RGB.ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.Reflection.Type).ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Reflection.Size.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Reflection.Transparency
                      .ToString("F3", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Reflection.Offset.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.Reflection.Blur.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.SoftEdge.Radius.ToString("F2", inv)))
              .Append('\n');
            // Table shapes throw on Fill/Line; their cell text is
            // fingerprinted below (text, fill, borders, banding).
            if (shape.HasTable != Office.MsoTriState.msoTrue)
            try
            {
                var fill = shape.Fill;
                sb.Append("fill|").Append(
                    ((int)fill.Type).ToString(inv))
                  .Append('|')
                  .Append(fill.Transparency.ToString("F3", inv))
                  // Back colour and theme/brightness: a theme
                  // recolour can keep the resolved RGB.
                  .Append('|')
                  .Append(SlideHashText(() =>
                      fill.BackColor.RGB.ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)fill.ForeColor.ObjectThemeColor)
                          .ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      fill.ForeColor.Brightness
                          .ToString("F3", inv)));
                // Dormant fore colour hashed even under a
                // background fill (db0837d27): recolouring the
                // parked colour kept the hash and Reject
                // deleted the edit.
                sb.Append('|')
                  .Append(SlideHashText(() =>
                      fill.ForeColor.RGB.ToString(inv)));
                if (fill.Type !=
                        Office.MsoFillType.msoFillSolid &&
                    fill.Type !=
                        Office.MsoFillType.msoFillBackground &&
                    fill.Type != Office.MsoFillType.msoFillMixed)
                    // Gradient/pattern/texture stops are not
                    // fingerprinted: fail closed. Solid was
                    // missing from the exemption (db1037d27):
                    // every created solid shape hashed null.
                    return false;
                sb.Append('\n');
                var line = shape.Line;
                sb.Append("line|").Append(
                    ((int)line.Visible).ToString(inv))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      line.Transparency.ToString("F3", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)line.ForeColor.ObjectThemeColor)
                          .ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      line.ForeColor.Brightness
                          .ToString("F3", inv)));
                // Dormant line particles hashed even when the
                // line is invisible (db0837d27): dash/style/
                // back/colour/weight edits on a hidden line
                // kept the hash.
                sb.Append('|')
                  .Append(SlideHashText(() =>
                      line.ForeColor.RGB.ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      line.Weight.ToString("F2", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)line.DashStyle).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)line.Style).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      line.BackColor.RGB.ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)((dynamic)line).Cap).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)((dynamic)line).Join).ToString(inv)));
                if (line.Visible == Office.MsoTriState.msoTrue)
                    sb.Append('|')
                      .Append(line.ForeColor.RGB.ToString(inv))
                      .Append('|')
                      .Append(line.Weight.ToString("F2", inv))
                      .Append('|')
                      .Append(((int)line.DashStyle)
                          .ToString(inv))
                      .Append('|')
                      .Append(((int)line.BeginArrowheadStyle)
                          .ToString(inv))
                      .Append('|')
                      .Append(((int)line.EndArrowheadStyle)
                          .ToString(inv))
                      // Cap/join/arrowhead size/back colour
                      // were unhashed (db0407d27).
                      .Append('|')
                      .Append(SlideHashText(() =>
                          ((int)((dynamic)line).Cap).ToString(inv)))
                      .Append('|')
                      .Append(SlideHashText(() =>
                          ((int)((dynamic)line).Join).ToString(inv)))
                      .Append('|')
                      .Append(SlideHashText(() =>
                          ((int)line.BeginArrowheadLength)
                              .ToString(inv)))
                      .Append('|')
                      .Append(SlideHashText(() =>
                          ((int)line.BeginArrowheadWidth)
                              .ToString(inv)))
                      .Append('|')
                      .Append(SlideHashText(() =>
                          ((int)line.EndArrowheadLength)
                              .ToString(inv)))
                      .Append('|')
                      .Append(SlideHashText(() =>
                          ((int)line.EndArrowheadWidth)
                              .ToString(inv)))
                      .Append('|')
                      .Append(SlideHashText(() =>
                          line.BackColor.RGB.ToString(inv)))
                      .Append('|')
                      .Append(SlideHashText(() =>
                          ((int)line.Style).ToString(inv)));
                sb.Append('\n');
            }
            catch { return false; }
            string text = "";
            try
            {
                if (shape.HasTextFrame ==
                        Office.MsoTriState.msoTrue &&
                    shape.TextFrame.HasText ==
                        Office.MsoTriState.msoTrue)
                    text = shape.TextFrame.TextRange.Text ?? "";
            }
            catch { return false; }
            sb.Append(text.Length.ToString(inv)).Append(':')
              .Append(text).Append('\n');
            // Text-frame wrap/autosize/orientation/anchor/
            // margins were hashed only for table cells.
            if (shape.HasTextFrame ==
                    Office.MsoTriState.msoTrue)
                sb.Append("textframe|")
                  .Append(SlideHashText(() =>
                      ((int)shape.TextFrame.WordWrap)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)shape.TextFrame.AutoSize)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)shape.TextFrame.Orientation)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)shape.TextFrame.VerticalAnchor)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      shape.TextFrame.MarginLeft
                          .ToString("F2", inv))).Append(',')
                  .Append(SlideHashText(() =>
                      shape.TextFrame.MarginRight
                          .ToString("F2", inv))).Append(',')
                  .Append(SlideHashText(() =>
                      shape.TextFrame.MarginTop
                          .ToString("F2", inv))).Append(',')
                  .Append(SlideHashText(() =>
                      shape.TextFrame.MarginBottom
                          .ToString("F2", inv)))
                  .Append('\n');
            // TextFrame2 columns/autosize/word-art 3-D and the
            // shape's ThreeD bevel/extrusion/rotation/material
            // were unhashed (db0407d27): adding text columns or
            // a 3-D bevel kept the slide hash and Reject
            // deleted the edited slide. Each read guarded:
            // table/group shapes record "na" on both sides.
            sb.Append("textframe2|")
              .Append(SlideHashText(() =>
                  shape.TextFrame2.Column.Number
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.Column.Spacing
                      .ToString("F2", inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.TextFrame2.WordWrap)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.TextFrame2.AutoSize)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.TextFrame2.VerticalAnchor)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.TextFrame2.ThreeD.BevelTopType)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.Depth
                      .ToString("F2", inv)))
              // Text 3-D signed only bevel-top/depth
              // (db0837d27): bottom bevel, insets, contour/
              // extrusion colour and rotation were invisible.
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.TextFrame2.ThreeD.BevelBottomType)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.BevelTopInset
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.BevelBottomInset
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.ContourColor.RGB
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.ExtrusionColor.RGB
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.RotationX
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.RotationY
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.TextFrame2.ThreeD.RotationZ
                      .ToString("F2", inv)))
              .Append('\n');
            sb.Append("threed|")
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.Visible)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.BevelTopType)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.BevelBottomType)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.BevelTopDepth
                      .ToString("F2", inv))).Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.Depth.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.ExtrusionColor.RGB
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.ContourColor.RGB
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.ContourWidth
                      .ToString("F2", inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.PresetMaterial)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.PresetCamera)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.PresetLighting)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.RotationX.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.RotationY.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.RotationZ.ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.Perspective)
                      .ToString(inv))).Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.ProjectText)
                      .ToString(inv)))
              // Bevel insets/bottom depth, extrusion type/
              // direction, lighting direction/angle, field
              // of view and Z were unhashed (db0837d27).
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.BevelTopInset
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.BevelBottomDepth
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.BevelBottomInset
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.ExtrusionColorType)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.PresetExtrusionDirection)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  ((int)shape.ThreeD.PresetLightingDirection)
                      .ToString(inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.LightAngle
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.FieldOfView
                      .ToString("F2", inv)))
              .Append('|')
              .Append(SlideHashText(() =>
                  shape.ThreeD.Z.ToString("F2", inv)))
              .Append('\n');
            // Run-level font and hyperlinks are user edits too:
            // bolding a word or linking a run after creation was
            // invisible to a plain-text hash and Reject deleted
            // it. Same Runs(i) walk as TextRangeUnrestorable;
            // incomplete coverage fails closed.
            try
            {
                foreach (Ppt.PpMouseActivation act in new[]
                    { Ppt.PpMouseActivation.ppMouseClick,
                      Ppt.PpMouseActivation.ppMouseOver })
                {
                    var shapeAction = shape.ActionSettings[act];
                    sb.Append("shapeaction|")
                      .Append(((int)act).ToString(inv)).Append('|')
                      .Append(((int)shapeAction.Action)
                          .ToString(inv));
                    if (shapeAction.Action ==
                            Ppt.PpActionType.ppActionHyperlink &&
                        shapeAction.Hyperlink != null)
                        sb.Append('|')
                          .Append(shapeAction.Hyperlink.Address ?? "")
                          .Append('|')
                          .Append(shapeAction.Hyperlink.SubAddress
                              ?? "");
                    sb.Append('\n');
                }
                if (text.Length > 0 &&
                    shape.HasTextFrame ==
                        Office.MsoTriState.msoTrue &&
                    !AppendTextRunsFingerprint(sb, shape,
                        shape.TextFrame.TextRange, text, inv,
                        "run|"))
                    return false;
            }
            catch { return false; }
            if (shape.HasTable == Office.MsoTriState.msoTrue)
            {
                var table = CaptureTableState(shape);
                if (table == null || table.CellTexts == null ||
                    table.CellTexts.Exists(t => t == null))
                    return false;
                // Unknown (-1) banding/first-last or unreadable
                // row/column sizes were hashed as -1: a read
                // failure at stamp and at check produced the same
                // fingerprint, so restyling in between was deleted
                // by Reject. Fail closed instead.
                if (table.HorzBanding < 0 || table.VertBanding < 0 ||
                    table.FirstRow < 0 || table.LastRow < 0 ||
                    table.FirstColumn < 0 || table.LastColumn < 0 ||
                    table.RowHeights == null ||
                    table.ColumnWidths == null ||
                    table.RowHeights.Count != table.Rows ||
                    table.ColumnWidths.Count != table.Columns ||
                    table.RowHeights.Exists(h => h <= 0) ||
                    table.ColumnWidths.Exists(w => w <= 0))
                    return false;
                sb.Append("table|").Append(table.Rows).Append('x')
                  .Append(table.Columns).Append('|')
                  // Banding/first-last flags and row/column sizes
                  // were captured but never hashed: restyling the
                  // table after creation was deleted by Reject.
                  .Append(table.HorzBanding).Append(',')
                  .Append(table.VertBanding).Append(',')
                  .Append(table.FirstRow).Append(',')
                  .Append(table.LastRow).Append(',')
                  .Append(table.FirstColumn).Append(',')
                  .Append(table.LastColumn).Append('\n');
                foreach (double height in table.RowHeights)
                    sb.Append("rowh|")
                      .Append(height.ToString("F2", inv))
                      .Append('\n');
                foreach (double width in table.ColumnWidths)
                    sb.Append("colw|")
                      .Append(width.ToString("F2", inv))
                      .Append('\n');
                foreach (string cellText in table.CellTexts)
                    sb.Append(cellText.Length.ToString(inv))
                      .Append(':').Append(cellText).Append('\n');
                // Cell fill and borders: recolouring a cell was
                // invisible to the text-only table fingerprint.
                try
                {
                    for (int r = 1; r <= table.Rows; r++)
                        for (int c = 1; c <= table.Columns; c++)
                        {
                            var cell = shape.Table.Cell(r, c);
                            var cellFill = cell.Shape.Fill;
                            sb.Append("cellfill|")
                              .Append(r.ToString(inv)).Append(',')
                              .Append(c.ToString(inv)).Append('|')
                              .Append(((int)cellFill.Type)
                                  .ToString(inv))
                              // Transparency was unhashed:
                              // fading a cell (incl. an empty
                              // row/column cell) kept the hash.
                              .Append('|')
                              .Append(cellFill.Transparency
                                  .ToString("F3", inv));
                            if (cellFill.Type !=
                                    Office.MsoFillType.msoFillSolid &&
                                cellFill.Type !=
                                    Office.MsoFillType
                                        .msoFillBackground &&
                                cellFill.Type !=
                                    Office.MsoFillType.msoFillMixed)
                                return false;
                            // Dormant fore, back colour and
                            // theme/tint/brightness were
                            // unhashed (db1037d27): recolouring
                            // a background cell's parked fore
                            // or a theme cell keeping its RGB
                            // kept the hash.
                            sb.Append('|')
                              .Append(SlideHashText(() =>
                                  cellFill.ForeColor.RGB
                                      .ToString(inv)))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  cellFill.BackColor.RGB
                                      .ToString(inv)))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  ((int)cellFill.ForeColor.ObjectThemeColor)
                                      .ToString(inv)))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  cellFill.ForeColor.TintAndShade
                                      .ToString("F3", inv)))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  cellFill.ForeColor.Brightness
                                      .ToString("F3", inv)))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  ((int)cellFill.BackColor.ObjectThemeColor)
                                      .ToString(inv)))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  cellFill.BackColor.TintAndShade
                                      .ToString("F3", inv)))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  cellFill.BackColor.Brightness
                                      .ToString("F3", inv)));
                            foreach (Ppt.PpBorderType edge in new[]
                                { Ppt.PpBorderType.ppBorderTop,
                                  Ppt.PpBorderType.ppBorderLeft,
                                  Ppt.PpBorderType.ppBorderBottom,
                                  Ppt.PpBorderType.ppBorderRight,
                                  Ppt.PpBorderType
                                      .ppBorderDiagonalDown,
                                  Ppt.PpBorderType
                                      .ppBorderDiagonalUp })
                            {
                                var border = cell.Borders[edge];
                                sb.Append('|')
                                  .Append(((int)border.Visible)
                                      .ToString(inv));
                                // Style/transparency/back/
                                // theme/tint/brightness/cap/
                                // join and every dormant
                                // particle of a hidden border
                                // were unhashed (db1037d27):
                                // single->double border or
                                // fading it kept the hash.
                                sb.Append(',')
                                  .Append(SlideHashText(() =>
                                      border.ForeColor.RGB
                                          .ToString(inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      border.Weight
                                          .ToString("F2", inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      ((int)border.DashStyle)
                                          .ToString(inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      ((int)border.Style)
                                          .ToString(inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      border.Transparency
                                          .ToString("F3", inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      border.BackColor.RGB
                                          .ToString(inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      ((int)border.ForeColor.ObjectThemeColor)
                                          .ToString(inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      border.ForeColor.TintAndShade
                                          .ToString("F3", inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      border.ForeColor.Brightness
                                          .ToString("F3", inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      ((int)border.BackColor.ObjectThemeColor)
                                          .ToString(inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      border.BackColor.TintAndShade
                                          .ToString("F3", inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      border.BackColor.Brightness
                                          .ToString("F3", inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      ((int)((dynamic)border).Cap)
                                          .ToString(inv)))
                                  .Append(',')
                                  .Append(SlideHashText(() =>
                                      ((int)((dynamic)border).Join)
                                          .ToString(inv)));
                            }
                            // Cell run formatting: bolding/
                            // recolouring/aligning cell text was
                            // invisible (top-level shape text is
                            // empty, run loop never sees cells).
                            var cellFrame = cell.Shape.TextFrame;
                            var cellRange = cellFrame.TextRange;
                            var cellFont = cellRange.Font;
                            sb.Append("\ncellfont|")
                              .Append(r.ToString(inv)).Append(',')
                              .Append(c.ToString(inv)).Append('|')
                              .Append(cellFont.Name ?? "")
                              .Append('|')
                              .Append(cellFont.Size
                                  .ToString("F1", inv))
                              .Append('|')
                              .Append(((int)cellFont.Bold)
                                  .ToString(inv))
                              .Append('|')
                              .Append(((int)cellFont.Italic)
                                  .ToString(inv))
                              .Append('|')
                              .Append(SlideHashText(() =>
                                  cellFont.Color.RGB
                                      .ToString(inv)))
                              .Append('|')
                              .Append(((int)cellRange
                                  .ParagraphFormat.Alignment)
                                  .ToString(inv))
                              // Empty-cell formatting is a user
                              // edit too (format a blank row/
                              // column before typing): complex-
                              // script font, underline, margins
                              // and vertical anchor were
                              // unhashed and Reject deleted it.
                              .Append('|')
                              .Append(cellFont.NameComplexScript
                                  ?? "")
                              .Append('|')
                              .Append(((int)cellFont.Underline)
                                  .ToString(inv))
                              .Append('|')
                              .Append(cellFrame.MarginLeft
                                  .ToString("F2", inv))
                              .Append(',')
                              .Append(cellFrame.MarginRight
                                  .ToString("F2", inv))
                              .Append(',')
                              .Append(cellFrame.MarginTop
                                  .ToString("F2", inv))
                              .Append(',')
                              .Append(cellFrame.MarginBottom
                                  .ToString("F2", inv))
                              .Append('|')
                              .Append(((int)cellFrame
                                  .VerticalAnchor)
                                  .ToString(inv));
                            // Cell rich runs (db0437d27) +
                            // paragraph/bullet particles
                            // (db0507d27): the aggregate cell
                            // font reads mixed when words differ
                            // and cell paragraph alignment/bullet/
                            // spacing was unsigned, so moving
                            // bold/colour/bullet between words or
                            // paragraphs kept the slide hash.
                            // Same full run fingerprint as shape
                            // runs; incomplete coverage fails
                            // closed.
                            string cellText = cellRange.Text ?? "";
                            sb.Append('\n');
                            if (!AppendTextRunsFingerprint(sb,
                                    cell.Shape, cellRange, cellText,
                                    inv,
                                    "cellrun|" +
                                        r.ToString(inv) + "," +
                                        c.ToString(inv) + "|"))
                                return false;
                            sb.Append('\n');
                        }
                }
                catch { return false; }
            }
            if (shape.Type == Office.MsoShapeType.msoGroup)
            {
                foreach (Ppt.Shape item in shape.GroupItems)
                    if (!AppendShapeFingerprint(sb, item, inv))
                        return false;
            }
            return true;
        }

        /// <summary>Run-level fingerprint of one text range
        /// (db0507d27): legacy font, Font2 particles, paragraph
        /// alignment/bullet/spacing/indent/direction and run
        /// actions, shared by shape text, table cells and
        /// speaker-notes shapes. Each surface previously signed
        /// a different subset, so moving bold/colour/bullet/
        /// alignment between words on the unsigned surface kept
        /// the slide hash and Reject deleted the edited slide.
        /// False when run coverage is incomplete (fail closed).
        /// Sub-reads that can throw on a plain/no-bullet run
        /// record "na" on both sides.</summary>
        private static bool AppendTextRunsFingerprint(
            StringBuilder sb, Ppt.Shape shape, Ppt.TextRange range,
            string text, System.Globalization.CultureInfo inv,
            string prefix)
        {
            if (string.IsNullOrEmpty(text)) return true;
            if (shape == null || range == null) return false;
            int covered = 0, lastStart = -1;
            for (int i = 1; i <= 10000 && covered < text.Length; i++)
            {
                var run = range.Runs(i, 1);
                if (run == null || run.Start == lastStart) break;
                lastStart = run.Start;
                string runText = run.Text ?? "";
                if (runText.Length == 0) break;
                covered += runText.Length;
                var font = run.Font;
                sb.Append(prefix)
                  .Append(run.Start.ToString(inv)).Append('|')
                  .Append(runText.Length.ToString(inv)).Append('|')
                  .Append(font.Name ?? "").Append('|')
                  .Append(font.NameComplexScript ?? "").Append('|')
                  .Append(font.Size.ToString("F2", inv)).Append('|')
                  .Append(((int)font.Bold).ToString(inv)).Append('|')
                  .Append(((int)font.Italic).ToString(inv)).Append('|')
                  .Append(((int)font.Underline).ToString(inv))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font.Color.RGB.ToString(inv))).Append('|')
                  .Append(font.NameFarEast ?? "").Append('|')
                  .Append(font.NameOther ?? "").Append('|')
                  .Append(SlideHashText(() =>
                      font.BaselineOffset.ToString("F3", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font.Emboss).ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font.Shadow).ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font.Color.ObjectThemeColor)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      font.Color.Brightness.ToString("F3", inv)))
                  // Paragraph/bullet particles: alignment was
                  // aggregate-only and bullet type/character/
                  // font/size/colour, indent, spacing, line
                  // rules and text direction were unsigned.
                  .Append('|')
                  .Append(((int)run.ParagraphFormat.Alignment)
                      .ToString(inv)).Append('|')
                  .Append(((int)run.ParagraphFormat.Bullet.Visible)
                      .ToString(inv)).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)run.ParagraphFormat.Bullet.Type)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.Bullet.Character
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.Bullet.Font.Name))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.Bullet.Font.Size
                          .ToString("F2", inv))).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.Bullet.Font.Color.RGB
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.Bullet.RelativeSize
                          .ToString("F3", inv))).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.Bullet.StartValue
                          .ToString(inv))).Append('|')
                  .Append(run.IndentLevel.ToString(inv)).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.SpaceBefore
                          .ToString("F2", inv))).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.SpaceAfter
                          .ToString("F2", inv))).Append('|')
                  .Append(SlideHashText(() =>
                      run.ParagraphFormat.SpaceWithin
                          .ToString("F3", inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)run.ParagraphFormat.LineRuleWithin)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)run.ParagraphFormat.LineRuleBefore)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)run.ParagraphFormat.LineRuleAfter)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)run.ParagraphFormat.TextDirection)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)run.ParagraphFormat
                          .BaseLineAlignment).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)run.ParagraphFormat
                          .HangingPunctuation).ToString(inv)));
                // Font2 particles over the same run span
                // (db0437d27 shape runs; cells/notes now too).
                var font2 = shape.TextFrame2.TextRange.Characters[
                    run.Start, runText.Length].Font;
                sb.Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.Allcaps).ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.Smallcaps).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.Caps).ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.Strike).ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.DoubleStrikeThrough)
                          .ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      font2.Kerning.ToString("F2", inv))).Append('|')
                  .Append(SlideHashText(() =>
                      font2.Spacing.ToString("F2", inv))).Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.UnderlineStyle).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.UnderlineColor.RGB.ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.Highlight.RGB.ToString(inv))).Append('|')
                  .Append(SlideHashText(() =>
                      font2.Glow.Radius.ToString("F2", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.Glow.Color.RGB.ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.Glow.Transparency
                          .ToString("F3", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.Reflection.Type).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.Reflection.Size
                          .ToString("F2", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.Reflection.Transparency
                          .ToString("F3", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.Reflection.Offset
                          .ToString("F2", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.Reflection.Blur
                          .ToString("F2", inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.WordArtformat).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.Equalize).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() => font2.NameAscii))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      font2.NameComplexScript)).Append('|')
                  .Append(SlideHashText(() => font2.NameFarEast))
                  .Append('|')
                  .Append(SlideHashText(() => font2.NameOther))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)((dynamic)font2).LanguageID).ToString(inv)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      ((int)font2.SoftEdgeFormat).ToString(inv)))
                  .Append('|')
                  // ParagraphFormat2 particles (db0537d27):
                  // indent/tab-stop-only edits kept the hash.
                  .Append(SlideHashText(() =>
                      ParagraphFormat2Signature(shape, run.Start,
                          runText.Length)))
                  .Append('|')
                  .Append(SlideHashText(() =>
                      Font2FillLineShadowSignature(font2, inv)));
                foreach (Ppt.PpMouseActivation act in new[]
                    { Ppt.PpMouseActivation.ppMouseClick,
                      Ppt.PpMouseActivation.ppMouseOver })
                {
                    var runAction = run.ActionSettings[act];
                    sb.Append('|')
                      .Append(((int)runAction.Action)
                          .ToString(inv));
                    if (runAction.Action ==
                            Ppt.PpActionType.ppActionHyperlink &&
                        runAction.Hyperlink != null)
                        sb.Append(':')
                          .Append(runAction.Hyperlink.Address ?? "")
                          .Append(':')
                          .Append(runAction.Hyperlink.SubAddress
                              ?? "");
                }
                sb.Append('\n');
            }
            return covered >= text.Length;
        }

        private static string HashFingerprint(string text)
        {
            using (var sha = System.Security.Cryptography
                       .SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder();
                foreach (byte b in hash)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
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
        private static JournalSnapshot NotesSnapshot(Ppt.Slide slide,
            string afterText, bool applyDesign = true)
        {
            int length = 0;
            bool notesUnreadable = false;
            bool notesRunsUnrestorable = false;
            string before = "";
            JournalPptShapeState formatBefore = null;
            try
            {
                var shape = GetNotesBodyShape(slide);
                if (shape != null)
                    formatBefore = CaptureShapeState(shape);
                if (shape != null && shape.TextFrame != null)
                {
                    var range = shape.TextFrame.TextRange;
                    length = range.Length;
                    before = length > MaxSpeakerNotesChars
                        ? range.Characters(1, MaxSpeakerNotesChars).Text ?? ""
                        : range.Text ?? "";
                    // A short read is not an empty before-state:
                    // Reject would erase the real notes.
                    if (before.Length < Math.Min(length, MaxSpeakerNotesChars))
                        notesUnreadable = true;
                    notesRunsUnrestorable =
                        TextRangeUnrestorable(shape, range);
                }
            }
            catch { notesUnreadable = true; }
            bool persian = Agent.Database.DesignSystem
                .IsPersianText(afterText ?? "");
            var formatFields = PowerPointFidelity
                .TextDesignChangedFields(formatBefore, persian);
            return new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointNotesText,
                SlideIndex = slide.SlideIndex,
                SlideId = SafeSlideId(slide),
                BeforeText = before,
                AfterText = afterText,
                ShapeBefore = formatFields.Count > 0
                    ? formatBefore : null,
                ShapeAfter = formatFields.Count > 0
                    ? applyDesign
                        ? PowerPointFidelity.ExpectedTextDesignAfter(
                            formatBefore, persian,
                            Agent.Database.DesignSystem.Ppt
                                .PlanFor(true).FontName)
                        : PowerPointFidelity.CloneShape(formatBefore)
                    : null,
                ChangedFields = formatFields.Count > 0
                    ? formatFields : null,
                Truncated = notesUnreadable ||
                    (length > 0 && (formatBefore == null ||
                        formatBefore.RichTextFormat == null)) ||
                    length > MaxSpeakerNotesChars ||
                    notesRunsUnrestorable ||
                    (applyDesign && PowerPointFidelity
                        .TextDesignUnrestorable(formatBefore, persian))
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
        /// <summary>Script design for shape/notes text writes:
        /// Dari text gets RTL direction, right alignment (centre/
        /// justify preserved) and the complex-script font; Latin
        /// text gets LTR. shape.text and notes.* previously wrote
        /// Dari into an LTR shape with the theme CS font.</summary>
        public static void ApplyScriptTextDesign(
            Ppt.Shape shape, string text)
        {
            ApplyCellTextDesign(shape,
                Agent.Database.DesignSystem.IsPersianText(text ?? ""));
        }

        public static void ApplyCellTextDesign(
            Ppt.Shape cellShape, bool persian)
        {
            try
            {
                if (cellShape == null ||
                    cellShape.HasTextFrame !=
                        Office.MsoTriState.msoTrue) return;
                var range = cellShape.TextFrame.TextRange;
                int currentAlignment = 0;
                try
                {
                    currentAlignment =
                        (int)range.ParagraphFormat.Alignment;
                }
                catch { }
                range.ParagraphFormat.Alignment =
                    (Ppt.PpParagraphAlignment)PowerPointFidelity
                        .AlignmentForScript(currentAlignment, persian);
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
