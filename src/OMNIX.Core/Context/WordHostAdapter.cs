using System;
using System.Collections.Generic;
using System.Text;
using Word = Microsoft.Office.Interop.Word;
using Office = Microsoft.Office.Core;
using OMNIX.Core.Errors;
using OMNIX.Core.Tools;
using OMNIX.Core.Util;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Word adapter (spec Section 3, Layer 3): Document, Selection, Paragraphs, Headings, Tables,
    /// Track Changes/Comments. Write tool: rewrite_selected_text with a native Word UndoRecord.
    ///
    /// Performance invariant: large Word ranges are shortened through Range.Duplicate/End BEFORE
    /// the Text property is requested. Truncating a giant string after doc.Content.Text has already
    /// been materialized defeats the context limit and can pause Word on very large documents.
    /// </summary>
    public sealed class WordHostAdapter : IHostAdapter, IChangeReverter, IRequestScopeIdentityHost, IIndexedHostAdapter, IVisibleOfficeExecutionHost, IOfficeCapabilityHost, IOfficeRibbonHost, IOfficeAccessHost, Agent.IPlanVerificationHost, IStructuralLayoutHost, IWordReviewHost, IDocumentSearchProvider
    {
        private const int MaxRewriteSelectionChars = 50000;
        private const int MaxRewriteReplacementChars = 50000;
        private const int PreviewChars = 4000;

        private readonly Word.Application _app;
        private readonly Func<int> _maxChars;
        private Office.IRibbonUI _ribbonUi;
        // Approved rewrite target captured at preview time. The selection is
        // an implicit target: if the user clicks elsewhere (or edits) while
        // the confirmation is open, Apply must refuse rather than overwrite
        // whatever happens to be selected then.
        private string _pendingRewriteArgs;
        private string _pendingRewriteDocument;
        private int _pendingRewriteStart;
        private int _pendingRewriteEnd;
        private string _pendingRewriteBefore;
        // Story is part of the pin: a header/footer/footnote
        // selection can share offsets+text with the main-story
        // preview (repeated title) and was overwritten instead.
        private Word.WdStoryType _pendingRewriteStory;
        // Snapshot awaiting its after-format stamp (paragraph.write /
        // table.cell_text): Reject restores the BEFORE format, so the
        // format OMNIX left behind must be recorded at apply time or
        // a later user reformat is clobbered unseen.
        private JournalSnapshot _pendingParaSnapshot;
        private string _pendingParaArgs;

        public WordHostAdapter(Word.Application app, Func<int> maxChars)
        {
            _app = app;
            _maxChars = maxChars;
        }

        public HostType Host { get { return HostType.Word; } }
        public string HostDisplayName { get { return "Word"; } }

        public string CheckPostcondition(Newtonsoft.Json.Linq.JObject check) { return Agent.OfficePostconditions.WordCheck(_app, check); }

        /// <summary>Pane review list read: bounded like the document map
        /// (first MaxListedRevisions, total stated honestly).</summary>
        public WordReviewSnapshot ReadTrackedChanges()
        {
            var snapshot = new WordReviewSnapshot();
            var doc = CapabilityArgs.ActiveWordDocument(_app);
            if (doc == null) return snapshot;
            snapshot.TotalCount = doc.Revisions.Count;
            snapshot.TrackChangesOn = doc.TrackRevisions;
            snapshot.Revisions = WordReviewCom.ReadRevisions(
                doc.Revisions, WordReview.MaxListedRevisions);
            return snapshot;
        }

        public bool TryDecideRevision(int index, string expectedKey,
            bool accept, out string error)
        {
            error = null;
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) { error = "unavailable"; return false; }
                WordReviewCom.DecideRevision(doc, index, expectedKey, accept);
                return true;
            }
            catch (ArgumentException)
            {
                // Index shifted / key mismatch: the list the user saw is
                // stale; UI refreshes and asks again, nothing was decided.
                error = "changed";
                return false;
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("ui", "Decide revision failed", ex);
                error = ex.Message;
                return false;
            }
        }

        public string ReadOfficeAccess()
        {
            try
            {
                if (_app.Documents.Count == 0) return "host=Word; documentPresent=false; reason=No active document.";
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                return "host=Word; documentPresent=true; writeToolsExposed=true; readOnly=" + doc.ReadOnly +
                    "; protectionType=" + doc.ProtectionType + "; nativeOfficeValidationStillRequired=true; approvalRequired=true";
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
                return "Word direct object-model access: document/selection text, paragraphs/headings/tables metadata, main text plus available headers/footers/comments/footnotes/endnotes/text-frame stories, tracked-changes review list (read_document_map), current-view capture, and confirmed rewrite of the exact selected range and guarded paragraph-index creation/repair with native UndoRecord. OMNIX visibly navigates to the real Word range and activates the relevant native Ribbon tab when possible.";
            }
        }

        public void BindRibbon(Office.IRibbonUI ribbonUi) { _ribbonUi = ribbonUi; }

        public void RevealOperation(string toolName, ToolArguments args, OfficeExecutionStage stage)
        {
            // Lane B: Word reveals journaled nothing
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
                // Execution lowercases the capability id
                // (CapabilityArgs.Capability); reveal must too, or
                // "Paragraph.Write" ran with no follow-along.
                string capability = args.Get("capability", "")
                    .Trim().ToLowerInvariant();
                ActivateCapabilityRibbonTab(capability);
                try
                {
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    var target = OMNIX.Core.AiGateway.Http.ProviderProtocol
                        .ParseObjectBounded(args.Get("args", "{}"));
                    // Parse, never cast: paragraph/index/row may be
                    // "2", 2.0 or Persian digits; the old (int) cast
                    // threw and skipped even the scroll. A missing
                    // document likewise skipped everything.
                    int index = 0;
                    bool hasIndex = target != null &&
                        target["index"] != null &&
                        HostGuards.TryParseIntArg(
                            target["index"].ToString(), out index);
                    if (doc != null && capability == "paragraph.write" &&
                        target != null && target["paragraph"] != null &&
                        HostGuards.TryParseIntArg(
                            target["paragraph"].ToString(), out index) &&
                        index >= 1 && index <= doc.Paragraphs.Count)
                        doc.Paragraphs[index].Range.Select();
                    else if (doc != null && hasIndex && index >= 1 &&
                        (capability == "review.accept_one" ||
                         capability == "review.reject_one") &&
                        index <= doc.Revisions.Count)
                        doc.Revisions[index].Range.Select();
                    else if (doc != null && hasIndex && index >= 1 &&
                        capability == "comment.delete_one" &&
                        index <= doc.Comments.Count)
                        doc.Comments[index].Scope.Select();
                    else if (doc != null &&
                        (capability == "document.template_letter" ||
                         capability == "document.template_minutes" ||
                         capability == "document.template_cv" ||
                         capability == "document.template_inquiry" ||
                         capability == "document.template_proposal" ||
                         capability == "document.template_certificate" ||
                         capability == "document.template_contract" ||
                         capability == "document.template_petition" ||
                         capability == "document.template_introduction" ||
                         capability == "document.template_leave" ||
                         capability == "document.template_invitation" ||
                         capability == "document.template_notice" ||
                         capability == "document.template_resignation" ||
                         capability == "document.template_job_application" ||
                         capability == "document.template_commitment" ||
                         capability == "document.template_receipt" ||
                         capability == "document.template_guarantee") &&
                        stage == OfficeExecutionStage.Verify &&
                        doc.Paragraphs.Count >= 1)
                        // Templates append at the document end; at
                        // Verify show what was actually appended.
                        doc.Paragraphs[doc.Paragraphs.Count]
                            .Range.Select();
                    else if (capability.StartsWith("table.",
                                 StringComparison.Ordinal) &&
                        target != null && target["row"] != null &&
                        target["column"] != null &&
                        _app.Selection != null &&
                        _app.Selection.Tables.Count >= 1)
                    {
                        int row, column;
                        var table = _app.Selection.Tables[1];
                        if (HostGuards.TryParseIntArg(
                                target["row"].ToString(), out row) &&
                            HostGuards.TryParseIntArg(
                                target["column"].ToString(), out column) &&
                            row >= 1 && row <= table.Rows.Count &&
                            column >= 1 &&
                            column <= table.Columns.Count)
                            table.Cell(row, column).Range.Select();
                    }
                    if (_app.ActiveWindow != null && _app.Selection != null)
                        _app.ActiveWindow.ScrollIntoView(_app.Selection.Range, true);
                }
                catch { }
            }
            ActivateRelevantRibbonTab(toolName);
            try
            {
                var win = _app.ActiveWindow;
                if (win == null) return;

                if (toolName == ToolNames.ReadDocumentSection)
                {
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    if (doc == null) return;
                    // Read-only citation chip ("¶n"): select that paragraph
                    // and scroll it into view; nothing is written.
                    int paragraphIndex = 0;
                    if (HostGuards.TryParseIntArg(args.Get("paragraph", "0"), out paragraphIndex)
                        && paragraphIndex >= 1)
                    {
                        if (paragraphIndex > doc.Paragraphs.Count) return;
                        var paraRange = doc.Paragraphs[paragraphIndex].Range;
                        paraRange.Select();
                        win.ScrollIntoView(paraRange, true);
                        return;
                    }
                    string storyName = args.Get("story", "main");
                    Word.Range story = ResolveStoryRange(doc, storyName);
                    int start = args.Integer("start", story.Start, story.Start, story.End);
                    int count = args.Integer("count", 4000, 1, 4000);
                    Word.Range part = story.Duplicate;
                    part.Start = start;
                    part.End = Math.Min(story.End, start + count);
                    try
                    {
                        part.Select();
                        win.ScrollIntoView(part, true);
                    }
                    finally
                    {
                        // No FinalReleaseComObject: interop identity-unifies RCWs,
                        // so releasing could disconnect a shared reference.
                    }
                    return;
                }

                if (toolName == ToolNames.RewriteSelectedText || toolName == ToolNames.ReadSelection ||
                    toolName == ToolNames.CaptureCurrentViewAsImage)
                {
                    var sel = _app.Selection;
                    if (sel != null && sel.Range != null)
                        win.ScrollIntoView(sel.Range, true);
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("ui", "Word visible execution target reveal failed", ex);
            }
        }

        public bool TryActivateRibbonTab(string tabIdMso, out string error)
        {
            error = "";
            if (!OfficeRibbonMap.IsActivatableTabId(HostType.Word, tabIdMso))
            { error = "tab id is not in the governed Office map for Word"; return false; }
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
                HostType.Word, capability);
            string ignored;
            if (tab.Length > 0) TryActivateRibbonTab(tab, out ignored);
        }

        private void ActivateRelevantRibbonTab(string toolName)
        {
            string tab = null;
            switch (toolName)
            {
                case ToolNames.RewriteSelectedText:
                case ToolNames.SearchDocument:
                case ToolNames.ReadSelection: tab = "TabHome"; break;
                case ToolNames.ReadDocumentMap:
                case ToolNames.ReadDocumentSection:
                case ToolNames.CaptureCurrentViewAsImage: tab = "TabView"; break;
            }
            if (tab == null || _ribbonUi == null) return;
            try { _ribbonUi.ActivateTabMso(tab); }
            catch { }
        }

        public OfficeContext ReadScopeIdentity()
        {
            var doc = CapabilityArgs.ActiveWordDocument(_app);
            if (doc == null) throw new InvalidOperationException("No active Office document.");
            return new OfficeContext { Host = HostType.Word, DocumentName = doc.Name, DocumentPath = doc.FullName };
        }

        public OfficeContext ReadContext()
        {
            var ctx = new OfficeContext { Host = HostType.Word };
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) return ctx;
                ctx.DocumentName = doc.Name;
                ctx.DocumentPath = doc.FullName;
                ctx.HasTrackChanges = doc.TrackRevisions;
                ctx.CommentCount = doc.Comments.Count;

                var sel = _app.Selection;
                if (sel != null && sel.Range != null)
                {
                    ctx.SelectionAddress = "chars " + sel.Start + "–" + sel.End;
                    ctx.SelectionText = ReadRangeTextBounded(sel.Range, 200);
                }
                ctx.HeadingsPreview = BuildHeadings(doc);
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "WordHostAdapter.ReadContext failed", ex);
            }
            return ctx;
        }

        public string ReadSelection()
        {
            try
            {
                var sel = _app.Selection;
                if (sel == null || sel.Range == null) return "(no selection)";
                int cap = Math.Max(1, _maxChars());
                string text = ReadRangeTextBounded(sel.Range, cap);
                bool truncated = (sel.End - sel.Start) > cap;
                return "Selection (" + sel.Start + "–" + sel.End + "):\n" + text +
                       (truncated ? Environment.NewLine + "…[selection truncated before Word text materialization]" : "");
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "WordHostAdapter.ReadSelection failed", ex);
                return "(unable to read selection)";
            }
        }

        public string ReadDocument(int maxChars)
        {
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) return "(no document open)";

                int cap = Math.Max(1, Math.Min(maxChars, _maxChars()));
                var sb = new StringBuilder();
                sb.AppendLine("Document: " + doc.Name + " (" + doc.Paragraphs.Count + " paragraphs, "
                              + doc.Tables.Count + " tables)");
                if (doc.TrackRevisions) sb.AppendLine("[Track Changes is ON]");
                try
                {
                    int revisions = doc.Revisions.Count;
                    if (revisions > 0)
                        sb.AppendLine("[" + revisions + " tracked change(s) pending; " +
                            "read_document_map lists them]");
                }
                catch { }
                sb.AppendLine();

                int textBudget = Math.Max(1, cap - Math.Min(512, sb.Length + 128));
                var content = doc.Content;
                int originalLength = Math.Max(0, content.End - content.Start);
                sb.Append(ReadRangeTextBounded(content, textBudget));
                if (originalLength > textBudget)
                    sb.AppendLine(Environment.NewLine + "…[document text truncated before Word text materialization]");

                return TextUtil.Truncate(sb.ToString(), cap);
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "WordHostAdapter.ReadDocument failed", ex);
                return "(unable to read document)";
            }
        }

        /// <summary>
        /// search_document: native Range.Find (wdFindStop, no wildcards) over
        /// the main story, advancing the range past every match so a large
        /// document is searched without materializing Content.Text. Each hit
        /// returns its character span plus a bounded snippet around it.
        /// Read-only: Find on a detached range never moves the selection.
        /// </summary>
        public string SearchDocument(string query, int maxResults, int maxChars)
        {
            query = DocumentSearchPolicy.NormalizeQuery(query);
            if (query.Length == 0) return "(empty search query)";
            var doc = CapabilityArgs.ActiveWordDocument(_app);
            if (doc == null) return "(no document open)";

            int resultCap = DocumentSearchPolicy.ClampResults(maxResults);
            int charCap = DocumentSearchPolicy.ClampOutputChars(maxChars, _maxChars());
            var output = new StringBuilder();
            output.AppendLine(DocumentSearchPolicy.Header("Document", query));
            int count = 0;
            try
            {
                int documentStart = doc.Content.Start;
                int documentEnd = doc.Content.End;
                Word.Range searchRange = doc.Range(documentStart, documentEnd);
                int safety = 0;
                while (count < resultCap && output.Length < charCap &&
                       searchRange != null && safety++ < 10000)
                {
                    Word.Find finder = searchRange.Find;
                    finder.ClearFormatting();
                    finder.Text = query;
                    finder.Forward = true;
                    finder.Wrap = Word.WdFindWrap.wdFindStop;
                    finder.Format = false;
                    finder.MatchCase = false;
                    finder.MatchWholeWord = false;
                    finder.MatchWildcards = false;
                    finder.MatchSoundsLike = false;
                    finder.MatchAllWordForms = false;
                    // Arabic match options inherit from the user's
                    // last Find dialog otherwise.
                    finder.MatchAlefHamza = false;
                    finder.MatchDiacritics = false;
                    finder.MatchKashida = false;
                    finder.IgnoreSpace = false;
                    finder.IgnorePunct = false;
                    finder.MatchByte = false;
                    // The remaining Find-dialog options inherit
                    // too: MatchControl (bidi controls, RTL),
                    // prefix/suffix/phrase/fuzzy silently
                    // narrowed search_document to non-literal
                    // matches with wrong spans.
                    finder.MatchControl = false;
                    finder.MatchPrefix = false;
                    finder.MatchSuffix = false;
                    finder.MatchPhrase = false;
                    finder.MatchFuzzy = false;
                    finder.HanjaPhoneticHangul = false;
                    if (!finder.Execute()) break;

                    int matchStart = searchRange.Start;
                    int matchEnd = searchRange.End;
                    int snippetStart = Math.Max(documentStart, matchStart - 120);
                    int snippetEnd = Math.Min(documentEnd, matchEnd + 180);
                    string text = "";
                    try
                    {
                        text = doc.Range(snippetStart, snippetEnd).Text ?? "";
                    }
                    catch { text = ""; }
                    DocumentSearchPolicy.AppendBoundedLine(output,
                        "• chars " + matchStart + "–" + matchEnd + ": " +
                        DocumentSearchPolicy.NormalizeInline(text, 420), charCap);
                    count++;

                    int nextStart = Math.Max(matchEnd, matchStart + 1);
                    if (nextStart >= documentEnd) break;
                    searchRange = doc.Range(nextStart, documentEnd);
                }
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug",
                    "WordHostAdapter.SearchDocument failed", ex);
                if (count == 0) return "(unable to search document)";
                DocumentSearchPolicy.AppendBoundedLine(output,
                    "…[search stopped early; results above are partial]", charCap);
            }
            return DocumentSearchPolicy.Finish(output, count, resultCap, charCap);
        }

        public string ReadDocumentMap(int offset)
        {
            var doc = CapabilityArgs.ActiveWordDocument(_app);
            if (doc == null) throw new InvalidOperationException("No Word document is open.");

            var sb = new StringBuilder();
            sb.AppendLine("Word document: " + doc.Name
                + "; paragraphs=" + doc.Paragraphs.Count
                + "; tables=" + doc.Tables.Count
                + "; comments=" + doc.Comments.Count
                + "; fields=" + doc.Fields.Count
                + "; inlineShapes=" + doc.InlineShapes.Count
                + "; floatingShapes=" + doc.Shapes.Count);

            AppendStoryMap(sb, doc, "main", Word.WdStoryType.wdMainTextStory);
            AppendStoryMap(sb, doc, "footnotes", Word.WdStoryType.wdFootnotesStory);
            AppendStoryMap(sb, doc, "endnotes", Word.WdStoryType.wdEndnotesStory);
            AppendStoryMap(sb, doc, "comments", Word.WdStoryType.wdCommentsStory);
            AppendStoryMap(sb, doc, "textframes", Word.WdStoryType.wdTextFrameStory);
            AppendStoryMap(sb, doc, "primaryheader", Word.WdStoryType.wdPrimaryHeaderStory);
            AppendStoryMap(sb, doc, "primaryfooter", Word.WdStoryType.wdPrimaryFooterStory);
            AppendStoryMap(sb, doc, "firstpageheader", Word.WdStoryType.wdFirstPageHeaderStory);
            AppendStoryMap(sb, doc, "firstpagefooter", Word.WdStoryType.wdFirstPageFooterStory);
            AppendStoryMap(sb, doc, "evenheader", Word.WdStoryType.wdEvenPagesHeaderStory);
            AppendStoryMap(sb, doc, "evenfooter", Word.WdStoryType.wdEvenPagesFooterStory);
            // Tracked-changes review list: without it the model could only
            // accept/reject blind — no tool named the revisions, authors or
            // text. Bounded (first 50, short text) like every other read.
            try
            {
                int total = doc.Revisions.Count;
                sb.AppendLine(WordReview.FormatReviewList(
                    WordReviewCom.ReadRevisions(doc.Revisions, WordReview.MaxListedRevisions),
                    total, doc.TrackRevisions));
                if (total > 0)
                    sb.AppendLine("Accept/reject ONE via review.accept_one / review.reject_one " +
                        "{index,key} using the index and key= above (re-read this list after " +
                        "each decision: indexes shift), or all via review.accept_all / " +
                        "review.reject_all / review.accept_selection / review.reject_selection; " +
                        "each preview lists the revisions it consumes and cannot be journal-reverted.");
            }
            catch { sb.AppendLine("Tracked changes: could not be read from Word."); }
            sb.AppendLine("Read a listed story with read_document_section {story,segment,start,count} (segment 1-based, for multi-section headers/footers). This is direct Word object-model text, not a screenshot.");
            return sb.ToString();
        }

        public string ReadDocumentSection(ToolArguments args)
        {
            var doc = CapabilityArgs.ActiveWordDocument(_app);
            if (doc == null) throw new InvalidOperationException("No Word document is open.");

            string storyName = args.Get("story", "main");
            // Multi-section documents: StoryRanges[type] is only the
            // first segment; later sections' headers/footers were
            // unreachable. segment is 1-based (map reports count).
            int segment = args.Integer("segment", 1, 1, 64);
            Word.Range story = ResolveStoryRange(doc, storyName, segment);
            int start = args.Integer("start", story.Start, story.Start, story.End);
            int count = args.Integer("count", 4000, 1, 4000);
            int end = Math.Min(story.End, start + count);

            Word.Range part = null;
            try
            {
                part = story.Duplicate;
                part.Start = start;
                part.End = end;
                string text = part.Text ?? "";
                return "Word story=" + NormalizeStoryName(storyName) +
                    "; segment=" + segment + " [" + start + "," + end + "); nextStart="
                    + (end < story.End ? end.ToString() : "none") + "\n" + text;
            }
            finally
            {
                // Duplicate range left to the GC (see RevealOperation note).
            }
        }

        private static void AppendStoryMap(StringBuilder sb, Word.Document doc, string name, Word.WdStoryType type)
        {
            try
            {
                Word.Range range = doc.StoryRanges[type];
                if (range == null) return;
                int segments = 0;
                Word.Range cursor = range;
                while (cursor != null && segments < 64)
                {
                    segments++;
                    Word.Range next = null;
                    try { next = cursor.NextStoryRange; } catch { }
                    cursor = next;
                }
                sb.AppendLine("story=" + name + "; start=" + range.Start + "; endExclusive=" + range.End + "; segments=" + segments);
            }
            catch
            {
                // Story is absent in this document.
            }
        }

        private static Word.Range ResolveStoryRange(Word.Document doc, string storyName,
            int segment = 1)
        {
            Word.WdStoryType type = StoryType(storyName);
            try
            {
                Word.Range range = doc.StoryRanges[type];
                for (int i = 1; i < segment && range != null; i++)
                    range = range.NextStoryRange;
                if (range == null) throw new InvalidOperationException(
                    "Requested Word story segment is not present.");
                return range;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Word story '" + NormalizeStoryName(storyName) + "' is not present in this document.", ex);
            }
        }

        private static Word.WdStoryType StoryType(string storyName)
        {
            switch (NormalizeStoryName(storyName))
            {
                case "main": return Word.WdStoryType.wdMainTextStory;
                case "footnotes": return Word.WdStoryType.wdFootnotesStory;
                case "endnotes": return Word.WdStoryType.wdEndnotesStory;
                case "comments": return Word.WdStoryType.wdCommentsStory;
                case "textframes": return Word.WdStoryType.wdTextFrameStory;
                // "header"/"footer" are the names the tool schema
                // advertises; they mean the primary header/footer.
                case "header":
                case "primaryheader": return Word.WdStoryType.wdPrimaryHeaderStory;
                case "footer":
                case "primaryfooter": return Word.WdStoryType.wdPrimaryFooterStory;
                case "firstpageheader": return Word.WdStoryType.wdFirstPageHeaderStory;
                case "firstpagefooter": return Word.WdStoryType.wdFirstPageFooterStory;
                case "evenheader": return Word.WdStoryType.wdEvenPagesHeaderStory;
                case "evenfooter": return Word.WdStoryType.wdEvenPagesFooterStory;
                default: throw new ArgumentException("Unknown Word story. Use a story name returned by read_document_map.");
            }
        }

        private static string NormalizeStoryName(string storyName)
        {
            return (storyName ?? "main").Trim().Replace("_", "").Replace("-", "").ToLowerInvariant();
        }

        public byte[] CaptureChartAsImage(string chartName) { return null; }

        public byte[] CaptureSlideAsImage(int slideIndexOneBased) { return null; }

        public byte[] CaptureCurrentViewAsImage()
        {
            try
            {
                var sel = _app.Selection;
                if (sel == null || sel.Range == null) return null;
                if (sel.End - sel.Start > 20000) return null; // unbounded bitmap otherwise
                // CopyAsPicture writes to the user's clipboard: snapshot
                // and restore it, or skip capture (structural fallback)
                // when restoration cannot be guaranteed.
                byte[] captured = null;
                bool ran = ClipboardGuard.TryCapturePreservingClipboard(() =>
                {
                    captured = TempImageCapture.FromExporter(path =>
                    {
                    sel.Range.CopyAsPicture();
                    System.Windows.IDataObject data = System.Windows.Clipboard.GetDataObject();
                    if (data != null && data.GetDataPresent(System.Windows.DataFormats.Bitmap))
                    {
                        var bmp = data.GetData(System.Windows.DataFormats.Bitmap) as System.Windows.Media.Imaging.BitmapSource;
                        if (bmp != null)
                        {
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                            using (var fs = System.IO.File.Create(path))
                                enc.Save(fs);
                            return;
                        }
                    }
                    throw new InvalidOperationException("No bitmap on clipboard after CopyAsPicture.");
                    });
                }, "Word");
                return ran ? captured : null;
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug", "WordHostAdapter.CaptureCurrentViewAsImage failed", ex);
                return null;
            }
        }

        /// <summary>Real Word layout metrics for the structural check:
        /// paragraph lengths, table column widths vs cell content, header
        /// repeat, table width vs page content width. Bounded; only
        /// lengths/counts leave the adapter.</summary>
        public VisualLoop.StructuralLayout ReadStructuralLayout()
        {
            var layout = new VisualLoop.StructuralLayout();
            try
            {
                if (_app.Documents.Count == 0) return layout;
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) return layout;

                int paragraphs = 0;
                foreach (Word.Paragraph paragraph in doc.Paragraphs)
                {
                    if (paragraphs >= 200) break;
                    paragraphs++;
                    try
                    {
                        var range = paragraph.Range;
                        int chars = Math.Max(0, range.End - range.Start - 1);
                        if (range.Tables.Count == 0 && chars > layout.LongestParagraphChars)
                            layout.LongestParagraphChars = chars;
                        if (chars > layout.LongestLineChars)
                            layout.LongestLineChars = chars;
                    }
                    catch { }
                }
                layout.ParagraphCount = paragraphs;

                try
                {
                    var setup = doc.Sections[1].PageSetup;
                    layout.PageContentWidthPt =
                        setup.PageWidth - setup.LeftMargin - setup.RightMargin;
                }
                catch { }

                layout.TableCount = doc.Tables.Count;
                for (int t = 1; t <= Math.Min(doc.Tables.Count, 5); t++)
                {
                    try
                    {
                        var table = doc.Tables[t];
                        int cols = Math.Min(table.Columns.Count, 12);
                        double tableWidth = 0;
                        var widths = new double[cols];
                        for (int c = 0; c < cols; c++)
                        {
                            try { widths[c] = table.Columns[c + 1].Width; } catch { }
                            tableWidth += widths[c];
                            // ~7pt per character at 11pt body size.
                            layout.TableColumns.Add(new VisualLoop.LayoutColumn
                            {
                                WidthChars = widths[c] > 0 ? widths[c] / 7.0 : 0,
                                WrapText = true // Word cells always wrap
                            });
                        }
                        if (tableWidth > layout.TableWidthPt)
                            layout.TableWidthPt = tableWidth;
                        int colOffset = layout.TableColumns.Count - cols;
                        int rows = Math.Min(table.Rows.Count, 20);
                        for (int r = 1; r <= rows; r++)
                            for (int c = 1; c <= cols; c++)
                            {
                                try
                                {
                                    var cellRange = table.Cell(r, c).Range;
                                    int chars = Math.Max(0,
                                        cellRange.End - cellRange.Start - 2);
                                    var column = layout.TableColumns[colOffset + c - 1];
                                    // Wrapped cell: flag only text needing
                                    // very many lines in a narrow column.
                                    int lines = column.WidthChars > 0
                                        ? (int)Math.Ceiling(chars / column.WidthChars) : 0;
                                    if (lines > 12 &&
                                        chars > column.LongestContentChars)
                                        column.LongestContentChars = chars;
                                }
                                catch { }
                            }
                        if (table.Rows.Count > 10)
                        {
                            bool repeats = false;
                            try { repeats = table.Rows[1].HeadingFormat != 0; } catch { }
                            if (!repeats) layout.TablesMissingHeaderRepeat++;
                        }
                    }
                    catch { }
                }
                // Word table cells wrap, so narrow-column scoring would
                // false-positive; the >12-line cells above are re-scored
                // as unwrapped overflow signals.
                foreach (var column in layout.TableColumns)
                    if (column.LongestContentChars > 0) column.WrapText = false;
            }
            catch (Exception ex)
            {
                Logging.Logger.Error("startup-debug",
                    "WordHostAdapter.ReadStructuralLayout failed", ex);
            }
            return layout;
        }

        public string ListCapabilities(string query, int offset) { return OfficeCapabilityRegistry.Search(HostType.Word, query, offset); }
        /// <summary>Structures Range.Text replacement would destroy
        /// and a plain-text snapshot cannot restore. Shared by
        /// paragraph.write, table.cell_text and rewrite_selected_text:
        /// the cell/rewrite paths checked only fields/hyperlinks/
        /// nested tables (or nothing), so Reject restored plain text
        /// over a destroyed footnote/comment/picture and claimed
        /// success. Inspection failure = unrestorable.</summary>
        internal static bool WordRangeUnrestorable(Word.Range range)
        {
            try
            {
                return range.Fields.Count > 0 ||
                    range.Hyperlinks.Count > 0 ||
                    range.Bookmarks.Count > 0 ||
                    range.Footnotes.Count > 0 ||
                    range.Endnotes.Count > 0 ||
                    range.Comments.Count > 0 ||
                    range.InlineShapes.Count > 0 ||
                    range.Revisions.Count > 0 ||
                    range.ContentControls.Count > 0 ||
                    // Frames and subdocuments are destroyed by
                    // Range.Text replacement too (db0207d27).
                    range.Frames.Count > 0 ||
                    range.Subdocuments.Count > 0 ||
                    // Equations and floating (anchored) shapes
                    // are destroyed by Range.Text replacement too
                    // and a text snapshot cannot restore them;
                    // ShapeRange excludes InlineShapes, so both
                    // checks are needed. A range spanning a table
                    // likewise cannot be text-restored.
                    range.OMaths.Count > 0 ||
                    range.ShapeRange.Count > 0 ||
                    range.Tables.Count > 0;
            }
            catch { return true; }
        }

        public WritePreview PrepareCapability(string argumentsJson)
        {
            var preview = WordCapabilityEngine.Prepare(_app, argumentsJson);
            string snapshotCapability = null;
            try
            {
                var derived = WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability, argumentsJson);
                if (derived.Citations.Count > 0) preview.Citations = derived.Citations;
                preview.TargetLabel = derived.Label;
                // paragraph.write is the document builder; it had no
                // journal snapshot, so Reject was disabled for every
                // paragraph OMNIX wrote. Capture the exact before text
                // and offset now (Prepare already validated the target
                // and expectedBefore). Revert restores text only —
                // style/format of the before paragraph are not captured
                // (documented snapshot subset).
                var root = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}");
                string capability = Convert.ToString(root["capability"])
                    .Trim().ToLowerInvariant();
                snapshotCapability = capability;
                var args = root["args"] as Newtonsoft.Json.Linq.JObject;
                if (capability == "paragraph.write")
                {
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    // Parse, don't cast: the engines accept a numeric
                    // string paragraph, and a cast here silently
                    // dropped the journal snapshot for that shape.
                    int index = 0;
                    if (args != null)
                        try { index = WordParagraphWriter
                                  .ParagraphIndex(args); }
                        catch { index = 0; }
                    string after = StringArg(args, "text");
                    if (doc != null && index >= 1 && after != null)
                    {
                        if (index <= doc.Paragraphs.Count)
                        {
                            var paragraph = doc.Paragraphs[index];
                            var range = paragraph.Range;
                            string before = Agent.OfficePostconditions.WordText(range.Text ?? "");
                            // Structures Range.Text would destroy and the
                            // snapshot cannot restore: no Reject offered.
                            bool unrestorable =
                                WordRangeUnrestorable(range);
                            var snap = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.WordRangeText,
                                WordStart = range.Start,
                                BeforeText = before,
                                AfterText = after,
                                Truncated = unrestorable ||
                                    before.Length > 20000 ||
                                    after.Length > 20000 ||
                                    WordTrackChangesBlocker(doc)
                            };
                            CaptureWordAnchors(doc, snap, before.Length);
                            try
                            {
                                var style = range.get_Style()
                                    as Word.Style;
                                snap.HasWordParaState = true;
                                snap.WordParaStyle = style == null
                                    ? null : style.NameLocal;
                                snap.WordParaAlignment =
                                    (int)paragraph.Format.Alignment;
                                snap.WordParaReadingOrder =
                                    (int)paragraph.Format.ReadingOrder;
                                snap.WordParaSpaceAfter =
                                    paragraph.Format.SpaceAfter;
                                snap.HasWordParaSpaceBefore = true;
                                snap.WordParaSpaceBefore =
                                    paragraph.Format.SpaceBefore;
                                snap.WordParaLineSpacing =
                                    paragraph.Format.LineSpacing;
                                snap.WordParaLineSpacingRule =
                                    (int)paragraph.Format.LineSpacingRule;
                                snap.WordParaFontSize = range.Font.Size;
                                snap.WordParaFontBold = range.Font.Bold;
                                snap.WordParaFontName = range.Font.Name;
                                snap.WordParaFontSizeBi = range.Font.SizeBi;
                                snap.WordParaFontBoldBi = range.Font.BoldBi;
                                snap.WordParaFontNameBi = range.Font.NameBi;
                                snap.WordParaFontColorOle =
                                    (int)range.Font.Color;
                                // Mixed format (wdUndefined
                                // colour/size/bold, empty name)
                                // cannot be restored as one value.
                                if (WordParaStateIsMixed(
                                        snap.WordParaFontSize,
                                        snap.WordParaFontBold,
                                        snap.WordParaFontName,
                                        snap.WordParaFontSizeBi,
                                        snap.WordParaFontBoldBi,
                                        snap.WordParaFontNameBi,
                                        snap.WordParaFontColorOle))
                                    snap.Truncated = true;
                            }
                            catch { snap.HasWordParaState = false; snap.Truncated = true; }
                            preview.JournalSnapshot = snap;
                        }
                        else
                        {
                            // Append: the new paragraph starts at the
                            // final paragraph mark. Revert clears its
                            // text (guarded by exact after-text); the
                            // empty paragraph itself remains.
                            var appendSnap = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.WordRangeText,
                                WordStart = Math.Max(0, doc.Content.End - 1),
                                BeforeText = "",
                                // Apply inserts "\r" at WordStart first,
                                // so the landed range starts with it;
                                // without it the revert guard read
                                // "\r"+text-minus-last-char and could
                                // never match.
                                AfterText = "\r" + after,
                                Truncated = after.Length > 20000 ||
                                    WordTrackChangesBlocker(doc)
                            };
                            CaptureWordAnchors(doc, appendSnap, 0);
                            preview.JournalSnapshot = appendSnap;
                        }
                    }
                }
                if ((capability == "document.template_letter" ||
                     capability == "document.template_minutes" ||
                     capability == "document.template_cv" ||
                     capability == "document.template_inquiry" ||
                     capability == "document.template_proposal" ||
                     capability == "document.template_certificate" ||
                     capability == "document.template_contract" ||
                     capability == "document.template_petition" ||
                     capability == "document.template_introduction" ||
                     capability == "document.template_leave" ||
                     capability == "document.template_invitation" ||
                     capability == "document.template_notice" ||
                     capability == "document.template_resignation" ||
                     capability == "document.template_job_application" ||
                     capability == "document.template_commitment" ||
                     capability == "document.template_receipt" ||
                     capability == "document.template_guarantee") && args != null)
                {
                    // Appended template snapshot: before is empty at the
                    // insertion point, after is the exact joined template
                    // text. Revert clears it only while unchanged; with
                    // tracked changes/revisions the after-state is not a
                    // plain range, so keep evidence but offer no revert.
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    if (doc != null)
                    {
                        var plan = WordLane.PlanTemplate(capability, args);
                        bool blank = doc.Content.End - doc.Content.Start <= 1 &&
                            doc.Tables.Count == 0 && doc.Shapes.Count == 0 &&
                            doc.InlineShapes.Count == 0;
                        string after = (blank ? "" : "\r") +
                            plan.JoinedText + "\r";
                        var templateSnap = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.WordRangeText,
                            WordStart = blank ? 0 :
                                Math.Max(0, doc.Content.End - 1),
                            BeforeText = "",
                            AfterText = after,
                            Truncated = after.Length > 20000 ||
                                doc.TrackRevisions || doc.Revisions.Count > 0
                        };
                        CaptureWordAnchors(doc, templateSnap, 0);
                        preview.JournalSnapshot = templateSnap;
                    }
                }
                string story = WordReview.HeaderFooterStory(capability);
                if (story != null && args != null)
                {
                    // header/footer writes had no snapshot, so Reject was
                    // disabled. Capture section + story + exact before
                    // text; revert resolves the same header/footer (a
                    // main-story offset would overwrite body text).
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    // Every header/footer apply writes CleanField
                    // (trimmed) text; snapshot the exact after-state
                    // or the revert guard compares against padded
                    // text and always refuses.
                    string rawAfter = StringArg(args, "text");
                    string after = rawAfter == null ? null :
                        WordReview.AppliedHeaderFooterText(capability,
                            rawAfter);
                    var section = _app.Selection.Sections[1];
                    var target = doc == null ? null :
                        WordReviewCom.HeaderFooter(doc, section.Index, story);
                    if (target != null && after != null)
                    {
                        string before = WordReviewCom.TrimStoryText(
                            target.Range.Text ?? "");
                        // One fingerprint read decides both the
                        // evidence-only stamp and the stored
                        // identity; two reads could disagree.
                        string fingerprint =
                            WordReviewCom.SectionFingerprint(section);
                        bool headerTruncated =
                            WordReviewCom.HeaderFooterSnapshotBlocker(
                                doc, target.Range, before, after) != null ||
                            HeaderFooterIdentityBlocker(
                                target, section, capability) != null ||
                            fingerprint == null;
                        // Uniform-rich before-format (db0507d27):
                        // text-only capture restored a bold/red/
                        // underlined/centred header in whatever
                        // format apply left. Capture the format
                        // particles; unreadable/mixed (incl. a
                        // paragraph mark differing from the text)
                        // stays evidence-only.
                        string beforeFormat = headerTruncated
                            ? null
                            : WordReviewCom
                                .HeaderFooterUniformFormat(
                                    target.Range);
                        if (beforeFormat == null)
                            headerTruncated = true;
                        preview.JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.WordHeaderFooterText,
                            WordSectionIndex = section.Index,
                            WordSectionCount = doc.Sections.Count,
                            WordSectionFingerprint = fingerprint,
                            WordStory = story,
                            WordHeaderLinkToPrevious =
                                target.LinkToPrevious ? 1 : 0,
                            // Stamp that capture verified uniform
                            // single-paragraph format; pre-fix
                            // entries lack it and stay evidence-only
                            // (mixed originals are undetectable
                            // from plain text at revert time).
                            WordHeaderFooterFormatVerified =
                                !headerTruncated,
                            WordHeaderFooterBeforeFormat =
                                beforeFormat,
                            BeforeText = before,
                            AfterText = after,
                            // Fields/shapes/tables/tracked revisions are
                            // not captured: keep the entry as evidence
                            // but offer no partial revert.
                            Truncated = headerTruncated
                        };
                    }
                }
                if (capability == "table.cell_text" && args != null)
                {
                    // Word table cell text had no snapshot (the PPT
                    // equivalent is fully journalled): capture the
                    // cell range start + before/after text; revert
                    // reuses the guarded WordRangeText path.
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    string after = StringArg(args, "text");
                    int row = 0, column = 0;
                    // Same digit-aware parse apply uses: "۱"/"1.0"
                    // must not silently drop the journal snapshot.
                    // Missing row/column default to 1 exactly as
                    // apply does (CapabilityArgs.I fallback); the
                    // old 0 skipped the snapshot while apply wrote
                    // R1C1 with no Reject.
                    bool rowGiven = args["row"] != null &&
                        args["row"].Type !=
                            Newtonsoft.Json.Linq.JTokenType.Null;
                    bool columnGiven = args["column"] != null &&
                        args["column"].Type !=
                            Newtonsoft.Json.Linq.JTokenType.Null;
                    if (rowGiven)
                        HostGuards.TryParseIntArg(
                            Convert.ToString(args["row"]), out row);
                    else row = 1;
                    if (columnGiven)
                        HostGuards.TryParseIntArg(
                            Convert.ToString(args["column"]), out column);
                    else column = 1;
                    if (doc != null && after != null &&
                        _app.Selection.Tables.Count >= 1)
                    {
                        var table = _app.Selection.Tables[1];
                        if (row >= 1 && row <= table.Rows.Count &&
                            column >= 1 &&
                            column <= table.Columns.Count)
                        {
                            var cell = table.Cell(row, column);
                            string before = (cell.Range.Text ?? "")
                                .TrimEnd('\r', '\a');
                            bool unrestorable =
                                WordRangeUnrestorable(cell.Range);
                            try
                            {
                                // Nested table inside the cell.
                                if (cell.Range.Tables.Count > 0)
                                    unrestorable = true;
                            }
                            catch { unrestorable = true; }
                            var cellSnap = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.WordRangeText,
                                WordStart = cell.Range.Start,
                                BeforeText = before,
                                AfterText = after,
                                Truncated = unrestorable ||
                                    before.Length > 20000 ||
                                    after.Length > 20000 ||
                                    doc.TrackRevisions ||
                                    doc.Revisions.Count > 0
                            };
                            CaptureWordAnchors(doc, cellSnap,
                                before.Length);
                            // Apply restyles the cell (Dari RTL/Bi
                            // font): capture the paragraph format
                            // so Reject restores it too, exactly
                            // like paragraph.write.
                            try
                            {
                                if (cell.Range.Paragraphs.Count >= 1)
                                {
                                    var para = cell.Range.Paragraphs[1];
                                    var style = cell.Range.get_Style()
                                        as Word.Style;
                                    cellSnap.HasWordParaState = true;
                                    cellSnap.WordParaStyle = style == null
                                        ? null : style.NameLocal;
                                    cellSnap.WordParaAlignment =
                                        (int)para.Format.Alignment;
                                    cellSnap.WordParaReadingOrder =
                                        (int)para.Format.ReadingOrder;
                                    cellSnap.WordParaSpaceAfter =
                                        para.Format.SpaceAfter;
                                    cellSnap.WordParaLineSpacing =
                                        para.Format.LineSpacing;
                                    cellSnap.WordParaLineSpacingRule =
                                        (int)para.Format.LineSpacingRule;
                                    cellSnap.WordParaFontSize =
                                        cell.Range.Font.Size;
                                    cellSnap.WordParaFontBold =
                                        cell.Range.Font.Bold;
                                    cellSnap.WordParaFontName =
                                        cell.Range.Font.Name;
                                    cellSnap.WordParaFontSizeBi =
                                        cell.Range.Font.SizeBi;
                                    cellSnap.WordParaFontBoldBi =
                                        cell.Range.Font.BoldBi;
                                    cellSnap.WordParaFontNameBi =
                                        cell.Range.Font.NameBi;
                                    cellSnap.WordParaFontColorOle =
                                        (int)cell.Range.Font.Color;
                                    // Only Paragraphs[1] format is
                                    // captured: a multi-paragraph
                                    // cell would flatten the rest.
                                    if (cell.Range.Paragraphs.Count > 1 ||
                                        WordParaStateIsMixed(
                                            cellSnap.WordParaFontSize,
                                            cellSnap.WordParaFontBold,
                                            cellSnap.WordParaFontName,
                                            cellSnap.WordParaFontSizeBi,
                                            cellSnap.WordParaFontBoldBi,
                                            cellSnap.WordParaFontNameBi,
                                            cellSnap.WordParaFontColorOle))
                                        cellSnap.Truncated = true;
                                }
                            }
                            catch { cellSnap.HasWordParaState = false; cellSnap.Truncated = true; }
                            preview.JournalSnapshot = cellSnap;
                        }
                    }
                }
                if (capability == "text.find_replace" && args != null)
                {
                    // Plain-text find/replace snapshot: occurrence
                    // positions in the simulated after-text plus a hash
                    // guard of the whole expected after-text. Anything
                    // the simulation cannot describe exactly (^ codes,
                    // tracked changes, fields, huge documents) gets no
                    // snapshot and the preview already said why.
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    string find = CapabilityArgs.S(args, "find", "");
                    string replace = CapabilityArgs.S(args, "replace", "");
                    int length = doc == null ? 0 :
                        Math.Max(0, doc.Content.End - doc.Content.Start);
                    if (doc != null && length <= WordReview.MaxSimulatedChars &&
                        !doc.TrackRevisions && doc.Revisions.Count == 0 &&
                        doc.Fields.Count == 0)
                    {
                        var plan = WordReview.SimulateFindReplace(
                            doc.Content.Text ?? "", find, replace,
                            CapabilityArgs.B(args, "matchCase"),
                            CapabilityArgs.B(args, "wholeWord"));
                        if (plan.Reversible)
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.WordFindReplace,
                                // Literal text Word matched/wrote
                                // (^^ unescaped), not the raw args.
                                BeforeText = plan.LiteralFind ?? find,
                                AfterText = plan.LiteralReplace ?? replace,
                                WordOccurrences = plan.AfterPositions,
                                WordGuardHash = WordReview.GuardHash(plan.AfterText),
                                WordGuardLength = plan.AfterText.Length
                            };
                    }
                }
                if (capability == "bookmark.delete" && args != null)
                {
                    // Kind 13: capture the bookmark's exact range so
                    // Reject can recreate it. Main-story, non-column
                    // bookmarks only; anything else stays evidence.
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    string name = StringArg(args, "name");
                    if (doc != null && name != null &&
                        doc.Bookmarks.Exists(name.Trim()))
                    {
                        var bookmark = doc.Bookmarks[name.Trim()];
                        var range = bookmark.Range;
                        string text = range.Text ?? "";
                        string whole = doc.Content.Text ?? "";
                        bool column = false;
                        try { column = bookmark.Column; } catch { }
                        preview.JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.WordBookmark,
                            BookmarkName = name.Trim(),
                            WordStart = range.Start,
                            WordEnd = range.End,
                            BeforeText = text,
                            WordGuardHash = WordReview.GuardHash(whole),
                            WordGuardLength = whole.Length,
                            Truncated = column ||
                                range.StoryType !=
                                    Word.WdStoryType.wdMainTextStory ||
                                text.Length > 20000 ||
                                whole.Length > WordReview.MaxSimulatedChars ||
                                doc.TrackRevisions ||
                                doc.Revisions.Count > 0
                        };
                    }
                }
            }
            catch
            {
                // Targeting is best-effort, but a failed before-
                // snapshot must never be silent: the user approves
                // believing Reject can undo this. Mark any partial
                // snapshot non-reversible and say so in the preview
                // the user is about to approve.
                bool snapshotCapable =
                    snapshotCapability == "paragraph.write" ||
                    snapshotCapability == "document.template_letter" ||
                    snapshotCapability == "document.template_minutes" ||
                    snapshotCapability == "document.template_cv" ||
                    snapshotCapability == "document.template_inquiry" ||
                    snapshotCapability == "document.template_proposal" ||
                    snapshotCapability == "document.template_certificate" ||
                    snapshotCapability == "document.template_contract" ||
                    snapshotCapability == "document.template_petition" ||
                    snapshotCapability == "document.template_introduction" ||
                    snapshotCapability == "document.template_leave" ||
                    snapshotCapability == "document.template_invitation" ||
                    snapshotCapability == "document.template_notice" ||
                    snapshotCapability == "document.template_resignation" ||
                    snapshotCapability == "document.template_job_application" ||
                    snapshotCapability == "document.template_commitment" ||
                    snapshotCapability == "document.template_receipt" ||
                    snapshotCapability == "document.template_guarantee" ||
                    snapshotCapability == "table.cell_text" ||
                    snapshotCapability == "text.find_replace" ||
                    WordReview.HeaderFooterStory(
                        snapshotCapability) != null;
                if (snapshotCapable)
                {
                    if (preview.JournalSnapshot != null)
                        preview.JournalSnapshot.Truncated = true;
                    preview.DetailsEn = (preview.DetailsEn ?? "") +
                        "\nWarning: the before-snapshot could not be captured, so this change will not be revertible from the journal.";
                    preview.DetailsFa = (preview.DetailsFa ?? "") +
                        "\nهشدار: تصویرِ قبل گرفته نشد؛ این تغییر از ژورنال قابل برگشت نخواهد بود.";
                }
            }
            if (preview.JournalSnapshot != null &&
                (preview.JournalSnapshot.HasWordParaState ||
                 preview.JournalSnapshot.Kind ==
                     JournalRevertKind.WordHeaderFooterText) &&
                !preview.JournalSnapshot.Truncated)
            {
                _pendingParaSnapshot = preview.JournalSnapshot;
                _pendingParaArgs = argumentsJson;
            }
            return preview;
        }

        // Snapshot arg parsing must be apply's parsing
        // (CapabilityArgs.B/I): matchCase:1 previewed reversible
        // while the bool.TryParse snapshot simulated case-
        // insensitively, and row "2.0"/Persian digits applied with
        // no snapshot at all.

        /// <summary>Capture ±64-char surrounding anchors (main story)
        /// so revert can prove identity, not just offset+text.</summary>
        private static void CaptureWordAnchors(Word.Document doc,
            JournalSnapshot snap, int beforeLength)
        {
            try
            {
                int start = snap.WordStart;
                int contentStart = doc.Content.Start;
                int contentEnd = doc.Content.End;
                int beforeFrom = Math.Max(contentStart,
                    start - WordReview.AnchorChars);
                snap.WordAnchorBefore = beforeFrom < start
                    ? NormalizeWordText(
                        doc.Range(beforeFrom, start).Text ?? "")
                    : "";
                int afterFrom = Math.Min(contentEnd,
                    start + Math.Max(0, beforeLength));
                int afterTo = Math.Min(contentEnd,
                    afterFrom + WordReview.AnchorChars);
                snap.WordAnchorAfter = afterFrom < afterTo
                    ? NormalizeWordText(
                        doc.Range(afterFrom, afterTo).Text ?? "")
                    : "";
            }
            catch
            {
                snap.WordAnchorBefore = null;
                snap.WordAnchorAfter = null;
                snap.Truncated = true;
            }
        }

        private static bool WordAnchorsMatch(Word.Document doc,
            JournalSnapshot snap, string after)
        {
            if (snap.WordAnchorBefore == null &&
                snap.WordAnchorAfter == null)
                return WordReview.AnchorMatches("", 0, after, null, null);
            try
            {
                int start = snap.WordStart;
                int beforeFrom = Math.Max(doc.Content.Start,
                    start - WordReview.AnchorChars);
                string liveBefore = beforeFrom < start
                    ? NormalizeWordText(
                        doc.Range(beforeFrom, start).Text ?? "")
                    : "";
                int afterFrom = start + after.Length;
                int afterTo = Math.Min(doc.Content.End,
                    afterFrom + WordReview.AnchorChars);
                string liveAfter = afterFrom < afterTo
                    ? NormalizeWordText(
                        doc.Range(afterFrom, afterTo).Text ?? "")
                    : "";
                return WordReview.AnchorMatches(
                    liveBefore + after + liveAfter, liveBefore.Length,
                    after, snap.WordAnchorBefore, snap.WordAnchorAfter);
            }
            catch { return false; }
        }

        /// <summary>Track Changes ON (or pending revisions) makes
        /// apply/revert land as tracked revisions, not the plain
        /// range the journal guard compares: no Reject offered, and
        /// revert refuses if it was turned on after apply.</summary>
        private static bool WordTrackChangesBlocker(Word.Document doc)
        {
            try
            {
                return doc == null || doc.TrackRevisions ||
                       doc.Revisions.Count > 0;
            }
            catch { return true; }
        }

        /// <summary>Mixed runs report wdUndefined (9999999) size/bold
        /// and an empty font name; the snapshot stores single values
        /// and restore skips exactly those fields, flattening the
        /// paragraph while text read-back reports success. Any mixed
        /// field therefore disables Reject (mixed colour already
        /// did; mixed bold/size/name did not).</summary>
        internal static bool WordParaStateIsMixed(
            double size, int bold, string name,
            double sizeBi, int boldBi, string nameBi, int colorOle)
        {
            // nameBi too: uniform Latin font with mixed
            // complex-script names captured "" and revert's
            // fallback flattened Dari runs to the Latin name.
            return size >= 1000 || sizeBi >= 1000 ||
                   (bold != -1 && bold != 0) ||
                   (boldBi != -1 && boldBi != 0) ||
                   string.IsNullOrEmpty(name) ||
                   string.IsNullOrEmpty(nameBi) ||
                   colorOle == 9999999;
        }

        /// <summary>One-line signature of every paragraph/font value
        /// Reject restores, so apply-time and revert-time states
        /// compare exactly. Null when unreadable.</summary>
        internal static string WordParaStateSignature(Word.Range range)
        {
            try
            {
                var style = range.get_Style() as Word.Style;
                var para = range.Paragraphs[1];
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                // Italic/underline/highlight/strikethrough,
                // space-before, indents and keep/page-break flags
                // are user reformatting too: they were invisible
                // to the guard, so revert clobbered them while
                // claiming the before-format was restored.
                string signature = string.Join("|", new[]
                {
                    style == null ? "" : style.NameLocal ?? "",
                    ((int)para.Format.Alignment).ToString(inv),
                    ((int)para.Format.ReadingOrder).ToString(inv),
                    para.Format.SpaceAfter.ToString("F2", inv),
                    para.Format.LineSpacing.ToString("F2", inv),
                    ((int)para.Format.LineSpacingRule).ToString(inv),
                    range.Font.Size.ToString("F2", inv),
                    range.Font.Bold.ToString(inv),
                    range.Font.Name ?? "",
                    range.Font.SizeBi.ToString("F2", inv),
                    range.Font.BoldBi.ToString(inv),
                    range.Font.NameBi ?? "",
                    ((int)range.Font.Color).ToString(inv),
                    range.Font.Italic.ToString(inv),
                    range.Font.ItalicBi.ToString(inv),
                    ((int)range.Font.Underline).ToString(inv),
                    ((int)range.HighlightColorIndex).ToString(inv),
                    range.Font.StrikeThrough.ToString(inv),
                    para.Format.SpaceBefore.ToString("F2", inv),
                    para.Format.LeftIndent.ToString("F2", inv),
                    para.Format.RightIndent.ToString("F2", inv),
                    para.Format.FirstLineIndent.ToString("F2", inv),
                    para.Format.KeepWithNext.ToString(inv),
                    para.Format.KeepTogether.ToString(inv),
                    para.Format.PageBreakBefore.ToString(inv),
                    para.Format.WidowControl.ToString(inv)
                });
                // Character/paragraph particles beyond the
                // subset above are user reformatting too
                // (db0337d27): all-caps/hidden/superscript,
                // script font names, auto spacing, contextual
                // spacing, shading, borders, tab stops and
                // language/proofing were invisible to the
                // guard, so revert clobbered them. Each read
                // is guarded; a throwing particle records
                // "na" and the aggregate check below fails
                // closed (db0907d27).
                signature += "|" + string.Join("|", new[]
                {
                    WordSafeText(() =>
                        range.Font.AllCaps.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.SmallCaps.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Hidden.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.DoubleStrikeThrough
                            .ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Superscript.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Subscript.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Emboss.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Engrave.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Outline.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Shadow.ToString(inv)),
                    WordSafeText(() => range.Font.NameAscii ?? ""),
                    WordSafeText(() => range.Font.NameOther ?? ""),
                    WordSafeText(() =>
                        range.Font.NameFarEast ?? ""),
                    WordSafeText(() =>
                        ((int)range.Font.UnderlineColor)
                            .ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Kerning.ToString("F2", inv)),
                    WordSafeText(() =>
                        range.Font.Spacing.ToString("F2", inv)),
                    WordSafeText(() =>
                        range.Font.Scaling.ToString(inv)),
                    WordSafeText(() =>
                        range.Font.Position.ToString(inv)),
                    WordSafeText(() => para.Format.SpaceBeforeAuto
                        .ToString(inv)),
                    WordSafeText(() => para.Format.SpaceAfterAuto
                        .ToString(inv)),
                    WordSafeText(() =>
                        ((dynamic)para.Format).ContextualSpacing
                            .ToString(inv)),
                    WordSafeText(() => para.Format.MirrorIndents
                        .ToString(inv)),
                    WordSafeText(() => para.Format.LineUnitBefore
                        .ToString("F2", inv)),
                    WordSafeText(() => para.Format.LineUnitAfter
                        .ToString("F2", inv)),
                    WordSafeText(() => para.Format.NoLineNumber
                        .ToString(inv)),
                    WordSafeText(() =>
                        ((int)para.Format.Shading
                            .BackgroundPatternColor)
                            .ToString(inv)),
                    WordSafeText(() =>
                        ((int)para.Format.Shading
                            .ForegroundPatternColor)
                            .ToString(inv)),
                    WordSafeText(() =>
                        ((int)para.Format.Shading.Texture)
                            .ToString(inv)),
                    WordSafeText(() =>
                    {
                        var borders = new List<string>();
                        foreach (Word.WdBorderType kind in new[]
                            { Word.WdBorderType.wdBorderLeft,
                              Word.WdBorderType.wdBorderTop,
                              Word.WdBorderType.wdBorderRight,
                              Word.WdBorderType.wdBorderBottom })
                        {
                            var border =
                                para.Format.Borders[kind];
                            borders.Add(
                                ((int)border.LineStyle)
                                    .ToString(inv) + "," +
                                ((int)border.LineWidth)
                                    .ToString(inv) + "," +
                                ((int)border.Color)
                                    .ToString(inv));
                        }
                        return string.Join(";", borders);
                    }),
                    WordSafeText(() =>
                    {
                        var stops = new List<string>();
                        foreach (Word.TabStop stop in
                            para.Format.TabStops)
                            stops.Add(stop.Position
                                    .ToString("F2", inv) + "," +
                                ((int)stop.Alignment)
                                    .ToString(inv) + "," +
                                ((int)stop.Leader)
                                    .ToString(inv));
                        return string.Join(";", stops);
                    }),
                    WordSafeText(() =>
                        ((int)range.LanguageID).ToString(inv)),
                    // Complex-script proofing language
                    // (db0807d27) was unsigned: changing only
                    // LanguageIDBi kept the guard signature.
                    WordSafeText(() =>
                        ((int)((dynamic)range).LanguageIDBi).ToString(inv)),
                    WordSafeText(() =>
                        range.NoProofing.ToString(inv))
                });
                // Paragraph 2+ alignment/reading order in a
                // multi-paragraph range was unhashed (only [1]
                // was read). Past 50 paragraphs only the count
                // was signed, so realigning paragraph 60 kept
                // the signature (db0337d27). Sign every
                // paragraph (alignment, reading order, outline
                // level) up to an honest cap; past it return
                // null so Reject disables instead of guessing.
                int paraCount = range.Paragraphs.Count;
                if (paraCount > 2000) return null;
                signature += "|paras=" + paraCount.ToString(inv);
                foreach (Word.Paragraph each in
                    range.Paragraphs)
                    // Spacing/indents/keep flags on paragraph
                    // 2+ were invisible (db0407d27): only
                    // alignment/reading-order/outline signed.
                    signature += "|" +
                        ((int)each.Format.Alignment)
                            .ToString(inv) + "," +
                        ((int)each.Format.ReadingOrder)
                            .ToString(inv) + "," +
                        WordSafeText(() =>
                            ((int)each.OutlineLevel)
                                .ToString(inv)) + "," +
                        WordSafeText(() =>
                            each.Format.SpaceBefore
                                .ToString("F2", inv)) + "," +
                        WordSafeText(() =>
                            each.Format.SpaceAfter
                                .ToString("F2", inv)) + "," +
                        WordSafeText(() =>
                            each.Format.LeftIndent
                                .ToString("F2", inv)) + "," +
                        WordSafeText(() =>
                            each.Format.RightIndent
                                .ToString("F2", inv)) + "," +
                        WordSafeText(() =>
                            each.Format.FirstLineIndent
                                .ToString("F2", inv)) + "," +
                        WordSafeText(() =>
                            each.Format.LineSpacing
                                .ToString("F2", inv)) + "," +
                        WordSafeText(() =>
                            each.Format.KeepWithNext
                                .ToString(inv)) + "," +
                        WordSafeText(() =>
                            each.Format.KeepTogether
                                .ToString(inv)) + "," +
                        WordSafeText(() =>
                            each.Format.PageBreakBefore
                                .ToString(inv));
                // Rich runs (db0407d27): the aggregate
                // range.Font above reads mixed/undefined when
                // characters differ, so moving bold/colour/size
                // from one word to another kept the signature
                // and revert clobbered the user's rich
                // formatting. Sign coalesced per-character runs;
                // past the cap fail closed (null).
                string rich = WordRichRunSignature(range, inv);
                if (rich == null) return null;
                signature += "|rich=" + rich;
                // Aggregate "na" fail-closed (db0907d27):
                // the aggregate particles above still
                // recorded "na" on both sides, so an edit
                // to an unreadable particle kept the guard
                // signature and revert clobbered it (rich
                // runs already fail closed). A font literally
                // named "na" also disables Reject, honestly.
                foreach (string segment in signature.Split(
                             new[] { '|', ',', ';', ':' }))
                    if (segment == "na") return null;
                // Fixed-length hash (db0337d27): the raw
                // signature was journal-capped at 1000 chars
                // without marking truncated, so a long
                // signature persisted truncated and the revert
                // compare full-vs-truncated always
                // false-blocked Reject.
                return WordReview.GuardHash(signature);
            }
            catch { return null; }
        }

        /// <summary>Coalesced per-character font runs of a
        /// range (run length + font key), or null past the
        /// character cap / on unreadable characters: the
        /// caller then disables Reject instead of guessing.
        /// A throwing particle fails closed (null): the old
        /// "na" marker sat on both sides, so an edit to an
        /// unreadable particle kept the signature.</summary>
        private static string WordRichRunSignature(
            Word.Range range,
            System.Globalization.CultureInfo inv)
        {
            try
            {
                int charCount = range.Characters.Count;
                if (charCount > 20000) return null;
                var runs = new List<string>();
                string lastKey = null;
                int runLength = 0;
                foreach (Word.Range character in
                    range.Characters)
                {
                    var font = character.Font;
                    string key = string.Join(",", new[]
                    {
                        WordSafeText(() =>
                            font.Bold.ToString(inv)),
                        WordSafeText(() =>
                            font.Italic.ToString(inv)),
                        WordSafeText(() =>
                            font.Size.ToString("F2", inv)),
                        WordSafeText(() => font.Name ?? ""),
                        WordSafeText(() =>
                            ((int)font.Color).ToString(inv)),
                        WordSafeText(() =>
                            ((int)font.Underline)
                                .ToString(inv)),
                        WordSafeText(() =>
                            ((int)character
                                .HighlightColorIndex)
                                .ToString(inv)),
                        WordSafeText(() =>
                            font.Superscript.ToString(inv)),
                        WordSafeText(() =>
                            font.Subscript.ToString(inv)),
                        WordSafeText(() =>
                            font.StrikeThrough.ToString(inv)),
                        WordSafeText(() =>
                            font.AllCaps.ToString(inv)),
                        WordSafeText(() =>
                            font.Hidden.ToString(inv)),
                        WordSafeText(() =>
                            font.SizeBi.ToString("F2", inv)),
                        WordSafeText(() =>
                            font.BoldBi.ToString(inv)),
                        WordSafeText(() => font.NameBi ?? ""),
                        // Per-character particles the aggregate
                        // range.Font signs but the run key
                        // missed (db0837d27): moving ItalicBi/
                        // double-strike/small-caps/emboss/
                        // kerning/language between words kept
                        // the signature and revert clobbered it.
                        WordSafeText(() =>
                            font.ItalicBi.ToString(inv)),
                        WordSafeText(() =>
                            font.DoubleStrikeThrough.ToString(inv)),
                        WordSafeText(() =>
                            font.SmallCaps.ToString(inv)),
                        WordSafeText(() =>
                            font.Emboss.ToString(inv)),
                        WordSafeText(() =>
                            font.Engrave.ToString(inv)),
                        WordSafeText(() =>
                            font.Outline.ToString(inv)),
                        WordSafeText(() =>
                            font.Shadow.ToString(inv)),
                        WordSafeText(() =>
                            ((int)font.UnderlineColor)
                                .ToString(inv)),
                        WordSafeText(() =>
                            font.Kerning.ToString("F2", inv)),
                        WordSafeText(() =>
                            font.Spacing.ToString("F2", inv)),
                        WordSafeText(() =>
                            font.Scaling.ToString(inv)),
                        WordSafeText(() =>
                            font.Position.ToString(inv)),
                        WordSafeText(() => font.NameAscii ?? ""),
                        WordSafeText(() => font.NameOther ?? ""),
                        WordSafeText(() => font.NameFarEast ?? ""),
                        WordSafeText(() =>
                            ((int)character.LanguageID)
                                .ToString(inv)),
                        WordSafeText(() =>
                            ((int)((dynamic)character).LanguageIDBi)
                                .ToString(inv)),
                        WordSafeText(() =>
                            character.NoProofing.ToString(inv))
                    });
                    // Unreadable particle: fail closed
                    // instead of the blind "na" both-sides
                    // marker (db0837d27). Font names are the
                    // only free-text segments; a font literally
                    // named "na" also disables Reject, honestly.
                    foreach (string segment in key.Split(','))
                        if (segment == "na") return null;
                    if (key == lastKey) runLength++;
                    else
                    {
                        if (lastKey != null)
                            runs.Add(runLength.ToString(inv) +
                                ":" + lastKey);
                        lastKey = key;
                        runLength = 1;
                    }
                }
                if (lastKey != null)
                    runs.Add(runLength.ToString(inv) + ":" +
                        lastKey);
                return string.Join(";", runs);
            }
            catch { return null; }
        }

        private static string WordSafeText(Func<string> read)
        {
            try { return read() ?? ""; }
            catch { return "na"; }
        }

        /// <summary>Stamp the after-format signature onto the pending
        /// snapshot right after apply landed. Stamp failure disables
        /// Reject honestly instead of reverting format-blind.</summary>
        private void StampWordAfterParaState(
            JournalSnapshot snapshot)
        {
            if (snapshot == null) return;
            // Header/footer after-format stamp (db0507d27):
            // Reject guards on the format apply left behind,
            // so a later user reformat is never clobbered.
            if (snapshot.Kind ==
                    JournalRevertKind.WordHeaderFooterText)
            {
                try
                {
                    var hfDoc =
                        CapabilityArgs.ActiveWordDocument(_app);
                    var hfTarget = hfDoc == null ? null :
                        WordReviewCom.HeaderFooter(hfDoc,
                            snapshot.WordSectionIndex,
                            snapshot.WordStory);
                    snapshot.WordHeaderFooterAfterFormat =
                        hfTarget == null ? null :
                        WordReviewCom.HeaderFooterUniformFormat(
                            hfTarget.Range);
                    if (snapshot.WordHeaderFooterAfterFormat ==
                            null)
                        snapshot.Truncated = true;
                }
                catch { snapshot.Truncated = true; }
                return;
            }
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                string after = NormalizeWordText(snapshot.AfterText)
                    .TrimEnd('\r', '\a');
                if (doc == null || snapshot.WordStart < 0 ||
                    snapshot.WordStart >= doc.Content.End)
                { snapshot.Truncated = true; return; }
                var range = doc.Range(snapshot.WordStart,
                    Math.Min(doc.Content.End,
                        snapshot.WordStart +
                        Math.Max(1, after.Length)));
                snapshot.WordAfterParaState =
                    WordParaStateSignature(range);
                if (snapshot.WordAfterParaState == null)
                    snapshot.Truncated = true;
            }
            catch { snapshot.Truncated = true; }
        }

        /// <summary>String token only, else null (no snapshot): a cast
        /// or ToString would journal JSON/number text the apply never
        /// wrote, and the revert guard would then never match.</summary>
        private static string StringArg(
            Newtonsoft.Json.Linq.JObject args, string key)
        {
            var token = args == null ? null : args[key];
            return token != null &&
                token.Type == Newtonsoft.Json.Linq.JTokenType.String
                ? (string)token : null;
        }

        /// <summary>Word round-trips paragraph breaks as \r whatever
        /// line ending was written, so a multi-line after-text guard
        /// compared ordinally against the model argument (\n) always
        /// claimed the text had changed and Reject never worked.</summary>
        internal static string NormalizeWordText(string text)
        {
            return (text ?? "").Replace("\r\n", "\r").Replace("\n", "\r");
        }

        /// <summary>Model text must stay plain text: no C0 controls
        /// other than tab/line breaks (field/cell marks are document
        /// structure, not text) and no bidi-override spoofing — the
        /// Word analogue of the Excel formula-injection guard.</summary>
        private static void RejectTextInjection(string text, string toolName)
        {
            foreach (char c in text ?? "")
            {
                if (c == '\t' || c == '\r' || c == '\n') continue;
                if (char.IsControl(c) ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') || c == '\uFEFF')
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "Replacement text must be plain text (no control " +
                        "or bidi-override characters).", toolName,
                        "Remove invisible control characters and retry.");
            }
        }

        /// <summary>Undo journal revert for Word rewrites: restore the before
        /// text only if the after text is still exactly in place, so a later
        /// user edit is never silently overwritten.</summary>
        public bool TryRevertChange(JournalEntry entry, out string error)
        {
            error = null;
            var snapshot = entry != null ? entry.Snapshot : null;
            if (entry == null || !entry.CanRevert("Word") ||
                snapshot == null || snapshot.Truncated ||
                (snapshot.Kind != JournalRevertKind.WordRangeText &&
                 snapshot.Kind != JournalRevertKind.WordHeaderFooterText &&
                 snapshot.Kind != JournalRevertKind.WordFindReplace &&
                 snapshot.Kind != JournalRevertKind.WordBookmark))
            {
                error = "No before-snapshot exists for this change.";
                return false;
            }
            var activeDoc = CapabilityArgs.ActiveWordDocument(_app);
            if (activeDoc == null) { error = "No active Word document."; return false; }
            if (!entry.MatchesDocument(activeDoc.FullName))
            {
                error = "This change was made in a different document; open that document to revert it.";
                return false;
            }
            if (snapshot.Kind == JournalRevertKind.WordHeaderFooterText)
                return TryRevertHeaderFooter(snapshot, out error);
            if (snapshot.Kind == JournalRevertKind.WordFindReplace)
                return TryRevertFindReplace(snapshot, out error);
            if (snapshot.Kind == JournalRevertKind.WordBookmark)
                return TryRevertBookmark(snapshot, out error);
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) { error = "No active Word document."; return false; }
                string after = NormalizeWordText(snapshot.AfterText);
                if (snapshot.WordStart < 0 ||
                    snapshot.WordStart + after.Length > doc.Content.End)
                {
                    error = "The rewritten text has changed since OMNIX applied it; not reverting.";
                    return false;
                }
                if (doc.TrackRevisions || doc.Revisions.Count > 0)
                {
                    error = "Tracked changes are present; not reverting (the restore would land as a revision).";
                    return false;
                }
                var range = doc.Range(snapshot.WordStart, snapshot.WordStart + after.Length);
                string current = NormalizeWordText(range.Text)
                    .TrimEnd('\r', '\a');
                if (!string.Equals(current, after.TrimEnd('\r', '\a'), StringComparison.Ordinal) ||
                    !WordAnchorsMatch(doc, snapshot, after))
                {
                    error = "The rewritten text has changed since OMNIX applied it; not reverting.";
                    return false;
                }
                // Structures added AFTER apply (hyperlink, field,
                // comment, footnote over the same text): restoring
                // Range.Text would destroy them. The prepare-time
                // probe cannot see these; probe again at revert.
                if (WordRangeUnrestorable(range))
                {
                    error = "A hyperlink, field, comment or other structure was added to the rewritten text; not reverting.";
                    return false;
                }
                // Track Changes turned ON after apply: restoring
                // would land as a pending revision, not a revert.
                if (WordTrackChangesBlocker(doc))
                {
                    error = "Track Changes is on or revisions are pending; not reverting.";
                    return false;
                }
                // Missing after-format stamp (interleaved
                // previews cleared the single pending slot, or
                // stamping failed): reverting format-blind is
                // exactly what the stamp exists to prevent, so
                // refuse instead of skipping the guard.
                if (snapshot.HasWordParaState &&
                    string.IsNullOrEmpty(snapshot.WordAfterParaState))
                {
                    error = "The after-format stamp is missing; not reverting format-blind.";
                    return false;
                }
                // Format changed after apply (text untouched):
                // restoring the before-format would clobber the
                // user's own reformat.
                if (snapshot.HasWordParaState &&
                    !string.IsNullOrEmpty(snapshot.WordAfterParaState) &&
                    !string.Equals(WordParaStateSignature(
                        doc.Range(snapshot.WordStart,
                            Math.Min(doc.Content.End,
                                snapshot.WordStart + Math.Max(1,
                                    after.TrimEnd('\r', '\a')
                                        .Length)))),
                        snapshot.WordAfterParaState,
                        StringComparison.Ordinal))
                {
                    error = "The paragraph formatting has changed since OMNIX applied it; not reverting.";
                }
                // Validate every format value BEFORE mutating: a
                // setter throw after range.Text landed left a half-
                // revert whose retry failed the after-guard forever.
                if (snapshot.HasWordParaState &&
                    (snapshot.WordParaAlignment < 0 ||
                     snapshot.WordParaAlignment > 9 ||
                     snapshot.WordParaReadingOrder < 0 ||
                     snapshot.WordParaReadingOrder > 1 ||
                     snapshot.WordParaLineSpacingRule < 0 ||
                     snapshot.WordParaLineSpacingRule > 5 ||
                     double.IsNaN(snapshot.WordParaSpaceAfter) ||
                     double.IsInfinity(snapshot.WordParaSpaceAfter) ||
                     double.IsNaN(snapshot.WordParaLineSpacing) ||
                     double.IsInfinity(snapshot.WordParaLineSpacing) ||
                     snapshot.WordParaFontColorOle == 9999999))
                {
                    error = "The captured paragraph format is not restorable; not reverting.";
                    return false;
                }
                string before = NormalizeWordText(snapshot.BeforeText);
                string partialFailure = null;
                bool styleRestoreFailed = false;
                Word.UndoRecord undo = null;
                try
                {
                    try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX journal revert"); } catch { undo = null; }
                    range.Text = before;
                    try
                    {
                    // Restore the before paragraph format too:
                    // paragraph.write restyled it, text-only restore
                    // left the old text in the new Title/centred look.
                    if (snapshot.HasWordParaState)
                    {
                        var restored = doc.Range(snapshot.WordStart,
                            Math.Min(doc.Content.End,
                                snapshot.WordStart +
                                Math.Max(1, before.Length)));
                        if (!string.IsNullOrEmpty(snapshot.WordParaStyle))
                            try
                            {
                                restored.set_Style(
                                    (object)snapshot.WordParaStyle);
                            }
                            // Deleted/renamed before-style was
                            // swallowed and text-only read-back
                            // reported success in the wrong style.
                            catch { styleRestoreFailed = true; }
                        if (restored.Paragraphs.Count >= 1)
                        {
                            var fmt = restored.Paragraphs[1].Format;
                            fmt.Alignment = (Word.WdParagraphAlignment)
                                snapshot.WordParaAlignment;
                            fmt.ReadingOrder = (Word.WdReadingOrder)
                                snapshot.WordParaReadingOrder;
                            fmt.SpaceAfter =
                                (float)snapshot.WordParaSpaceAfter;
                            if (snapshot.HasWordParaSpaceBefore)
                                fmt.SpaceBefore =
                                    (float)snapshot.WordParaSpaceBefore;
                            fmt.LineSpacingRule = (Word.WdLineSpacing)
                                snapshot.WordParaLineSpacingRule;
                            fmt.LineSpacing =
                                (float)snapshot.WordParaLineSpacing;
                        }
                        if (snapshot.WordParaFontSize > 0 &&
                            snapshot.WordParaFontSize < 1000)
                        {
                            restored.Font.Size =
                                (float)snapshot.WordParaFontSize;
                            // Bi from its own captured value; old
                            // snapshots without it fall back to Latin.
                            if (snapshot.WordParaFontSizeBi > 0 &&
                                snapshot.WordParaFontSizeBi < 1000)
                                restored.Font.SizeBi =
                                    (float)snapshot.WordParaFontSizeBi;
                            else
                                restored.Font.SizeBi =
                                    (float)snapshot.WordParaFontSize;
                        }
                        if (snapshot.WordParaFontBold == -1 ||
                            snapshot.WordParaFontBold == 0)
                        {
                            restored.Font.Bold =
                                snapshot.WordParaFontBold;
                            if (snapshot.WordParaFontBoldBi == -1 ||
                                snapshot.WordParaFontBoldBi == 0)
                                restored.Font.BoldBi =
                                    snapshot.WordParaFontBoldBi;
                            else
                                restored.Font.BoldBi =
                                    snapshot.WordParaFontBold;
                        }
                        if (!string.IsNullOrEmpty(
                                snapshot.WordParaFontName))
                        {
                            restored.Font.Name =
                                snapshot.WordParaFontName;
                            if (!string.IsNullOrEmpty(
                                    snapshot.WordParaFontNameBi))
                                restored.Font.NameBi =
                                    snapshot.WordParaFontNameBi;
                            else
                                restored.Font.NameBi =
                                    snapshot.WordParaFontName;
                        }
                        if (snapshot.WordParaFontColorOle != 9999999)
                            restored.Font.Color = (Word.WdColor)
                                snapshot.WordParaFontColorOle;
                    }
                    }
                    catch (Exception formatEx)
                    {
                        // Honest partial: text already restored.
                        partialFailure = formatEx.Message;
                    }
                }
                finally { if (undo != null) { try { undo.EndCustomRecord(); } catch { } } }
                if (partialFailure != null)
                {
                    error = "Journal revert partially reverted: text restored, paragraph format failed (" +
                        partialFailure + "); inspect the document before retrying.";
                    return false;
                }
                // Read back: a silent no-op restore must not report
                // success and close the journal entry.
                var landed = doc.Range(snapshot.WordStart,
                    Math.Min(doc.Content.End,
                        snapshot.WordStart + before.Length));
                if (!string.Equals(
                        NormalizeWordText(landed.Text)
                            .TrimEnd('\r', '\a'),
                        before.TrimEnd('\r', '\a'),
                        StringComparison.Ordinal))
                {
                    error = "Journal revert read-back verification failed; inspect the document before retrying.";
                    return false;
                }
                if (styleRestoreFailed)
                {
                    error = "Journal revert restored the text but the before style '" +
                        snapshot.WordParaStyle +
                        "' could not be restored (deleted or renamed); not claiming full success.";
                    return false;
                }
                try { range.Select(); } catch { }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
        /// <summary>Recreate a deleted bookmark (kind 13) only while
        /// it is still absent and the main-story text is byte-exact
        /// as captured; a later edit refuses rather than anchoring
        /// the bookmark at stale offsets.</summary>
        private bool TryRevertBookmark(JournalSnapshot snapshot,
            out string error)
        {
            error = null;
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null)
                { error = "No active Word document."; return false; }
                if (string.IsNullOrEmpty(snapshot.BookmarkName) ||
                    doc.Bookmarks.Exists(snapshot.BookmarkName))
                {
                    error = "That bookmark exists again; not reverting.";
                    return false;
                }
                string whole = doc.Content.Text ?? "";
                if (whole.Length != snapshot.WordGuardLength ||
                    !string.Equals(WordReview.GuardHash(whole),
                        snapshot.WordGuardHash, StringComparison.Ordinal) ||
                    snapshot.WordStart < 0 ||
                    snapshot.WordEnd < snapshot.WordStart ||
                    snapshot.WordEnd > doc.Content.End)
                {
                    error = "The document text has changed since the " +
                        "bookmark was deleted; not reverting.";
                    return false;
                }
                Word.UndoRecord undo = null;
                try
                {
                    try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX journal revert"); } catch { undo = null; }
                    doc.Bookmarks.Add(snapshot.BookmarkName,
                        doc.Range(snapshot.WordStart, snapshot.WordEnd));
                }
                finally { if (undo != null) { try { undo.EndCustomRecord(); } catch { } } }
                if (!doc.Bookmarks.Exists(snapshot.BookmarkName) ||
                    doc.Bookmarks[snapshot.BookmarkName].Range.Start !=
                        snapshot.WordStart ||
                    doc.Bookmarks[snapshot.BookmarkName].Range.End !=
                        snapshot.WordEnd)
                {
                    error = "Bookmark revert read-back verification failed.";
                    return false;
                }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
        /// <summary>Restore a header/footer's before text, only if the
        /// after text is still exactly in place in the same section/story
        /// and nothing unrestorable (field/shape/table/revision) has been
        /// added since — restoring Range.Text would destroy those.</summary>
        /// <summary>LinkToPrevious / first-even-page identity
        /// blocker for a header/footer snapshot (see
        /// WordReview.HeaderFooterIdentityBlocker). Unreadable
        /// identity fails closed.</summary>
        private static string HeaderFooterIdentityBlocker(
            Word.HeaderFooter target, Word.Section section,
            string capability)
        {
            try
            {
                var setup = section.PageSetup;
                return WordReview.HeaderFooterIdentityBlocker(
                    target.LinkToPrevious, capability,
                    setup.DifferentFirstPageHeaderFooter != 0,
                    setup.OddAndEvenPagesHeaderFooter != 0);
            }
            catch { return "its section identity could not be read"; }
        }

        /// <summary>Shared section fingerprint (see
        /// WordReviewCom.SectionFingerprint): preview and capture
        /// read the same identity, so they cannot disagree on
        /// whether Reject will be offered.</summary>
        private static string SectionFingerprint(Word.Section section)
        {
            return WordReviewCom.SectionFingerprint(section);
        }

        private bool TryRevertHeaderFooter(JournalSnapshot snapshot, out string error)
        {
            error = null;
            // Defense in depth behind JournalEntry.Reversible:
            // a pre-fix entry never verified the original format,
            // so plain-text restore may flatten a mixed-format
            // header while claiming success.
            if (!snapshot.WordHeaderFooterFormatVerified ||
                string.IsNullOrEmpty(
                    snapshot.WordHeaderFooterBeforeFormat) ||
                string.IsNullOrEmpty(
                    snapshot.WordHeaderFooterAfterFormat))
            {
                error = "This header/footer change was recorded " +
                    "before format verification existed; its " +
                    "original formatting cannot be proven " +
                    "restorable, so it is kept as evidence only.";
                return false;
            }
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) { error = "No active Word document."; return false; }
                var target = WordReviewCom.HeaderFooter(
                    doc, snapshot.WordSectionIndex, snapshot.WordStory);
                if (target == null)
                {
                    error = "The section this change targeted no longer exists; not reverting.";
                    return false;
                }
                if (snapshot.WordHeaderLinkToPrevious >= 0 &&
                    (target.LinkToPrevious ? 1 : 0) !=
                        snapshot.WordHeaderLinkToPrevious)
                {
                    error = "The " + snapshot.WordStory +
                        " link-to-previous changed since OMNIX applied it; not reverting.";
                    return false;
                }
                // Section identity beyond the index/link: a section
                // inserted/deleted/replaced since capture shifts the
                // index onto a different section; refuse before
                // writing into it.
                try
                {
                    var liveSection = doc.Sections[
                        snapshot.WordSectionIndex];
                    if (!WordReview.SectionIdentityMatches(
                            snapshot.WordSectionCount,
                            snapshot.WordSectionFingerprint,
                            doc.Sections.Count,
                            SectionFingerprint(liveSection)))
                    {
                        error = "The document sections have changed since OMNIX applied this change; not reverting.";
                        return false;
                    }
                }
                catch
                {
                    if (snapshot.WordSectionCount >= 1)
                    {
                        error = "The section identity could not be read; not reverting.";
                        return false;
                    }
                }
                string current = WordReviewCom.TrimStoryText(target.Range.Text ?? "");
                if (!string.Equals(NormalizeWordText(current),
                        NormalizeWordText(WordReviewCom.TrimStoryText(
                            snapshot.AfterText)),
                        StringComparison.Ordinal))
                {
                    error = "The " + snapshot.WordStory +
                        " has changed since OMNIX applied it; not reverting.";
                    return false;
                }
                // Linked after apply: writing this section would
                // also rewrite earlier sections the snapshot never
                // captured.
                try
                {
                    if (target.LinkToPrevious)
                    {
                        error = "The " + snapshot.WordStory +
                            " is now linked to the previous section; not reverting.";
                        return false;
                    }
                }
                catch
                {
                    error = "The " + snapshot.WordStory +
                        " section identity could not be read; not reverting.";
                    return false;
                }
                string blocker = WordReviewCom.HeaderFooterSnapshotBlocker(
                    doc, target.Range, snapshot.BeforeText, snapshot.AfterText);
                if (blocker != null)
                {
                    error = "Cannot restore the " + snapshot.WordStory +
                        " because " + blocker + ".";
                    return false;
                }
                // Format guard (db0507d27): the live format
                // must still be the stamped after-format (or
                // already the before-format when apply never
                // landed); a user's later reformat of the same
                // text must not be clobbered by restoring the
                // before-format over it.
                string liveFormat = WordReviewCom
                    .HeaderFooterUniformFormat(target.Range);
                if (liveFormat == null ||
                    (!WordReview.HeaderFooterFormatMatches(
                         liveFormat,
                         snapshot.WordHeaderFooterAfterFormat) &&
                     !WordReview.HeaderFooterFormatMatches(
                         liveFormat,
                         snapshot.WordHeaderFooterBeforeFormat)))
                {
                    error = "The " + snapshot.WordStory +
                        " formatting has changed since OMNIX " +
                        "applied it; not reverting.";
                    return false;
                }
                Word.UndoRecord undo = null;
                bool formatRestored = false;
                try
                {
                    try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX journal revert"); } catch { undo = null; }
                    target.Range.Text = snapshot.BeforeText ?? "";
                    formatRestored = WordReviewCom
                        .RestoreHeaderFooterFormat(target.Range,
                            snapshot.WordHeaderFooterBeforeFormat);
                }
                finally { if (undo != null) { try { undo.EndCustomRecord(); } catch { } } }
                if (!formatRestored ||
                    !WordReview.HeaderFooterFormatMatches(
                        WordReviewCom.HeaderFooterUniformFormat(
                            target.Range),
                        snapshot.WordHeaderFooterBeforeFormat))
                {
                    error = "Journal revert could not restore " +
                        "the original " + snapshot.WordStory +
                        " formatting; inspect it before retrying.";
                    return false;
                }
                if (!string.Equals(
                        NormalizeWordText(WordReviewCom.TrimStoryText(
                            target.Range.Text ?? "")),
                        NormalizeWordText(WordReviewCom.TrimStoryText(
                            snapshot.BeforeText)),
                        StringComparison.Ordinal))
                {
                    error = "Journal revert read-back verification failed; inspect the " +
                        snapshot.WordStory + " before retrying.";
                    return false;
                }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        /// <summary>Undo a find/replace occurrence by occurrence (descending,
        /// so earlier positions stay valid). The whole main story must
        /// still hash to the expected after-text and every occurrence must
        /// still hold the replacement text before anything is touched, so
        /// a later user edit — or a document whose range offsets do not
        /// align with its text (fields, shapes) — refuses instead of
        /// corrupting text.</summary>
        private bool TryRevertFindReplace(JournalSnapshot snapshot, out string error)
        {
            error = null;
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) { error = "No active Word document."; return false; }
                if (snapshot.WordOccurrences == null ||
                    string.IsNullOrEmpty(snapshot.WordGuardHash) ||
                    doc.TrackRevisions || doc.Revisions.Count > 0)
                {
                    error = "Tracked changes are present; not reverting find/replace.";
                    return false;
                }
                string current = doc.Content.Text ?? "";
                if (current.Length != snapshot.WordGuardLength ||
                    !string.Equals(WordReview.GuardHash(current),
                        snapshot.WordGuardHash, StringComparison.Ordinal))
                {
                    error = "The document has changed since OMNIX applied this " +
                        "find/replace; not reverting.";
                    return false;
                }
                string find = snapshot.BeforeText ?? "";
                string replace = snapshot.AfterText ?? "";
                var positions = new List<int>(snapshot.WordOccurrences);
                positions.Sort();
                string expectedReverted;
                if (!WordReview.FindReplaceRevertPreflight(
                        current, positions, replace, find,
                        out expectedReverted))
                {
                    error = "A replaced occurrence no longer matches; not reverting.";
                    return false;
                }
                // Range offsets must address the same text the hash guard
                // proved; verify every occurrence through Word itself
                // before mutating any of them.
                int baseStart = doc.Content.Start;
                foreach (int position in positions)
                {
                    var probe = doc.Range(baseStart + position,
                        baseStart + position + replace.Length);
                    // A hyperlink/field/comment added over a replaced
                    // occurrence keeps the text (and hash) identical;
                    // restoring would destroy it.
                    if (WordRangeUnrestorable(probe))
                    {
                        error = "A hyperlink, field, comment or other structure was added over a replaced occurrence; not reverting.";
                        return false;
                    }
                    if (!string.Equals(probe.Text ?? "", replace, StringComparison.Ordinal))
                    {
                        error = "A replaced occurrence no longer matches; not reverting.";
                        return false;
                    }
                }
                Word.UndoRecord undo = null;
                int reverted = 0;
                try
                {
                    try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX journal revert"); } catch { undo = null; }
                    for (int i = positions.Count - 1; i >= 0; i--)
                    {
                        doc.Range(baseStart + positions[i],
                            baseStart + positions[i] + replace.Length).Text = find;
                        reverted++;
                    }
                }
                catch (Exception ex)
                {
                    error = "Journal revert partially reverted: " + reverted +
                        " of " + positions.Count +
                        " occurrences restored (" + ex.Message +
                        "); inspect the document before retrying.";
                    return false;
                }
                finally { if (undo != null) { try { undo.EndCustomRecord(); } catch { } } }
                // Read back the whole main story: a silent partial
                // restore must not close the journal entry.
                if (!string.Equals(doc.Content.Text ?? "",
                        expectedReverted, StringComparison.Ordinal))
                {
                    error = "Journal find/replace revert read-back verification failed; inspect the document before retrying.";
                    return false;
                }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public void ApplyCapability(string argumentsJson)
        {
            var pendingPara = string.Equals(_pendingParaArgs,
                    argumentsJson, StringComparison.Ordinal)
                ? _pendingParaSnapshot : null;
            _pendingParaSnapshot = null;
            _pendingParaArgs = null;
            // Group the whole capability into one native Word undo step where supported.
            Word.UndoRecord undo = null;
            try
            {
                try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX office capability"); } catch { undo = null; }
                WordCapabilityEngine.Apply(_app, argumentsJson);
            }
            finally
            {
                if (undo != null) { try { undo.EndCustomRecord(); } catch { } }
            }
            StampWordAfterParaState(pendingPara);
        }

        public WritePreview PrepareWrite(string toolName, string argumentsJson)
        {
            if (toolName == ToolNames.ExecuteOfficeCapability) return PrepareCapability(argumentsJson);
            if (toolName != ToolNames.RewriteSelectedText)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    "Tool '" + toolName + "' is not supported by Word.",
                    "WordHostAdapter.PrepareWrite", "Use rewrite_selected_text.");

            var args = ToolArguments.Parse(argumentsJson);
            var sel = RequireBoundedRewriteSelection(toolName);
            OfficeCapabilityWordLane.RequireWritable(
                CapabilityArgs.ActiveWordDocument(_app));
            string after = RequireBoundedReplacement(args, toolName);
            int selectedChars = Math.Max(0, sel.End - sel.Start);
            string before = ReadRangeTextBounded(sel.Range, PreviewChars);
            string beforeFull = null;
            try { beforeFull = sel.Range.Text ?? ""; } catch { }
            var pendingDoc = CapabilityArgs.ActiveWordDocument(_app);
            _pendingRewriteArgs = argumentsJson;
            _pendingRewriteDocument = pendingDoc == null ? "" : pendingDoc.FullName;
            _pendingRewriteStart = sel.Start;
            _pendingRewriteEnd = sel.End;
            _pendingRewriteBefore = beforeFull;
            JournalSnapshot rewriteSnap = null;
            if (beforeFull != null)
            {
                rewriteSnap = new JournalSnapshot
                {
                    Kind = JournalRevertKind.WordRangeText,
                    WordStart = sel.Start,
                    BeforeText = beforeFull,
                    AfterText = after,
                    // WordStart is a main-story offset: a header/
                    // footer/footnote selection cannot be reverted
                    // through doc.Range, so offer no revert there.
                    // Tracked changes likewise make the after-state
                    // a revision, not plain text.
                    Truncated = beforeFull.Length > 20000 ||
                        after.Length > 20000 ||
                        sel.Range.StoryType !=
                            Word.WdStoryType.wdMainTextStory ||
                        (pendingDoc != null &&
                         (pendingDoc.TrackRevisions ||
                          pendingDoc.Revisions.Count > 0) ||
                        WordRangeUnrestorable(sel.Range) ||
                        WordTrackChangesBlocker(pendingDoc) ||
                        sel.Range.Paragraphs.Count > 1 ||
                        WordParaStateIsMixed(
                            sel.Range.Font.Size, sel.Range.Font.Bold,
                            sel.Range.Font.Name, sel.Range.Font.SizeBi,
                            sel.Range.Font.BoldBi, sel.Range.Font.NameBi,
                            (int)sel.Range.Font.Color))
                };
                if (pendingDoc != null &&
                    sel.Range.StoryType == Word.WdStoryType.wdMainTextStory)
                    CaptureWordAnchors(pendingDoc, rewriteSnap,
                        beforeFull.Length);
            }
            _pendingRewriteStory = sel.Range.StoryType;

            return new WritePreview
            {
                ToolName = toolName,
                Title = "Word — rewrite selected text",
                TitleFa = "Word — بازنویسی متن انتخاب‌شده",
                SummaryEn = "Rewrite the selected text in Word",
                SummaryFa = "بازنویسی متن انتخاب‌شده در Word",
                DetailsEn = "Before: selected characters: " + selectedChars +
                            Environment.NewLine + TextUtil.Truncate(before, PreviewChars) +
                            "\nAfter — exact changes: replacement characters: " + after.Length +
                            Environment.NewLine + TextUtil.Truncate(after, PreviewChars),
                DetailsFa = "قبل: نویسه‌های انتخاب‌شده: " +
                            Localization.BidiText.LocalizeDigits(selectedChars.ToString(), true) +
                            Environment.NewLine + TextUtil.Truncate(before, PreviewChars) +
                            "\nبعد — تغییرات دقیق: نویسه‌های جایگزین: " +
                            Localization.BidiText.LocalizeDigits(after.Length.ToString(), true) +
                            Environment.NewLine + TextUtil.Truncate(after, PreviewChars),
                Before = "Selected characters: " + selectedChars + Environment.NewLine +
                         TextUtil.Truncate(before, PreviewChars) +
                         (selectedChars > PreviewChars ? Environment.NewLine + "…[preview truncated; mutation remains bounded to the selected range]" : ""),
                After = "Replacement characters: " + after.Length + Environment.NewLine + TextUtil.Truncate(after, PreviewChars) +
                        (after.Length > PreviewChars ? Environment.NewLine + "…[replacement preview truncated]" : ""),
                ArgumentsJson = argumentsJson,
                TargetLabel = "Word chars " + sel.Start + "–" + sel.End,
                Citations = new List<Agent.Database.CellCitation>
                {
                    new Agent.Database.CellCitation
                    {
                        Sheet = "Word chars " + sel.Start + "–" + sel.End,
                        Address = null,
                        Label = toolName,
                        Kind = Agent.Database.CitationKind.GeneralTarget
                    }
                },
                JournalSnapshot = rewriteSnap
            };
        }

        public void ApplyWrite(string toolName, string argumentsJson)
        {
            if (toolName == ToolNames.ExecuteOfficeCapability) { ApplyCapability(argumentsJson); return; }
            if (toolName != ToolNames.RewriteSelectedText)
                throw new OmnixException(ErrorCode.CORE_ERROR, "Unknown Word write tool: " + toolName, "", "");

            var args = ToolArguments.Parse(argumentsJson);
            string newText = RequireBoundedReplacement(args, toolName);
            var sel = RequireBoundedRewriteSelection(toolName);
            OfficeCapabilityWordLane.RequireWritable(
                CapabilityArgs.ActiveWordDocument(_app));
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                string currentBefore = null;
                try { currentBefore = sel.Range.Text ?? ""; } catch { }
                if (_pendingRewriteBefore == null
                    || !string.Equals(_pendingRewriteArgs, argumentsJson, StringComparison.Ordinal)
                    || doc == null
                    || !string.Equals(_pendingRewriteDocument, doc.FullName, StringComparison.OrdinalIgnoreCase)
                    || sel.Start != _pendingRewriteStart || sel.End != _pendingRewriteEnd
                    || sel.Range.StoryType != _pendingRewriteStory
                    || !string.Equals(currentBefore, _pendingRewriteBefore, StringComparison.Ordinal))
                    throw new OmnixException(ErrorCode.CORE_ERROR,
                        "The Word selection changed after the preview was approved; nothing was rewritten.",
                        toolName, "Re-select the exact text and approve the rewrite again.");
            }
            finally
            {
                _pendingRewriteArgs = null;
                _pendingRewriteBefore = null;
                _pendingRewriteDocument = null;
            }

            int rewriteStart = sel.Start;
            bool mainStory = sel.Range.StoryType ==
                Word.WdStoryType.wdMainTextStory;
            // Probe range in the SAME story, captured before the
            // write: non-main-story rewrites previously seeded
            // landed = expected and verified themselves.
            Word.Range probe = null;
            try { probe = sel.Range.Duplicate; } catch { }
            Word.UndoRecord undo = null;
            try
            {
                try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX rewrite_selected_text"); }
                catch { undo = null; }
                sel.Text = newText;
            }
            finally
            {
                if (undo != null)
                {
                    try { undo.EndCustomRecord(); } catch { }
                }
            }
            // Read back exactly what landed (line endings normalized):
            // a protected/partial write must fail loudly, not log
            // success.
            var writtenDoc = CapabilityArgs.ActiveWordDocument(_app);
            string expected = NormalizeWordText(newText);
            string landed = "";
            if (mainStory && writtenDoc != null)
            {
                int end = Math.Min(writtenDoc.Content.End,
                    rewriteStart + expected.Length);
                if (end >= rewriteStart)
                    landed = NormalizeWordText(
                        writtenDoc.Range(rewriteStart, end).Text);
            }
            else if (probe != null)
            {
                try
                {
                    probe.End = probe.Start + expected.Length;
                    landed = NormalizeWordText(probe.Text);
                }
                catch { landed = ""; }
            }
            if (!string.Equals(landed.TrimEnd('\r', '\a'),
                    expected.TrimEnd('\r', '\a'),
                    StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Rewrite read-back verification failed; inspect the document before retrying.");
            Logging.Logger.Install("Word write tool applied: rewrite_selected_text (replacement chars=" + newText.Length + ")");
        }

        private Word.Selection RequireBoundedRewriteSelection(string toolName)
        {
            if (CapabilityArgs.ActiveWordDocument(_app) == null)
                throw new OmnixException(ErrorCode.CORE_ERROR, "No Word document is open.", toolName, "Open a document and select the text to rewrite.");
            var sel = _app.Selection;
            if (sel == null || sel.Range == null)
                throw new OmnixException(ErrorCode.CORE_ERROR, "No active selection in Word.", toolName, "Select the text to rewrite first.");

            int length = Math.Max(0, sel.End - sel.Start);
            if (length <= 0)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    "rewrite_selected_text requires a non-empty selection.",
                    "The current Word selection is only a caret position.",
                    "Select the exact text that OMNIX should rewrite, then try again.");
            if (length > MaxRewriteSelectionChars)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    "The selected Word range is too large for one AI-approved rewrite.",
                    "Selected characters=" + length + "; limit=" + MaxRewriteSelectionChars + ".",
                    "Select a smaller section and approve it separately.");
            return sel;
        }

        private static string RequireBoundedReplacement(ToolArguments args, string toolName)
        {
            // String token only: ToolArguments.Get stringifies any
            // JSON value, so {"text":{...}} would insert JSON into
            // the document.
            var token = args.Token("text") ?? args.Token("value");
            if (token != null &&
                token.Type != Newtonsoft.Json.Linq.JTokenType.Null &&
                token.Type != Newtonsoft.Json.Linq.JTokenType.String)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    "Replacement text must be a string.", toolName,
                    "Send text as a JSON string.");
            string text = token == null ||
                token.Type == Newtonsoft.Json.Linq.JTokenType.Null
                ? "" : (string)token;
            RejectTextInjection(text, toolName);
            if (text.Length > MaxRewriteReplacementChars)
                throw new OmnixException(ErrorCode.CORE_ERROR,
                    "Replacement text is too large for one AI-approved rewrite.",
                    "Replacement characters=" + text.Length + "; limit=" + MaxRewriteReplacementChars + ".",
                    "Split the rewrite into smaller explicit changes.");
            return text;
        }

        private static string ReadRangeTextBounded(Word.Range range, int maxChars)
        {
            if (range == null) return string.Empty;
            int cap = Math.Max(1, maxChars);
            Word.Range bounded = null;
            try
            {
                bounded = range.Duplicate;
                int desiredEnd = bounded.Start + cap;
                if (bounded.End > desiredEnd) bounded.End = desiredEnd;
                return bounded.Text ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                // Duplicate range left to the GC (see RevealOperation note).
            }
        }

        private string BuildHeadings(Word.Document doc)
        {
            var sb = new StringBuilder();
            try
            {
                int count = 0;
                foreach (Word.Paragraph p in doc.Paragraphs)
                {
                    if (count++ >= 200) { sb.AppendLine("…"); break; }
                    // OutlineLevel, not the localized style name ("Heading 1"
                    // is not the name in a non-English Word UI).
                    int outline = 10;
                    try { outline = (int)p.OutlineLevel; } catch { }
                    if (outline >= 1 && outline <= 9)
                    {
                        string text = ReadRangeTextBounded(p.Range, 300).Trim('\r', '\a');
                        sb.AppendLine("Heading " + outline + ": " + text);
                        if (sb.Length >= 2000) { sb.AppendLine("…"); break; }
                    }
                }
            }
            catch { }
            return sb.Length == 0 ? "(no headings)" : TextUtil.Truncate(sb.ToString(), 2200);
        }
    }
}
