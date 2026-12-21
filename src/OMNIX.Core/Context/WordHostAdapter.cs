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
    public sealed class WordHostAdapter : IHostAdapter, IChangeReverter, IRequestScopeIdentityHost, IIndexedHostAdapter, IVisibleOfficeExecutionHost, IOfficeCapabilityHost, IOfficeAccessHost, Agent.IPlanVerificationHost, IStructuralLayoutHost, IWordReviewHost, IDocumentSearchProvider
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
            if (toolName == ToolNames.ExecuteOfficeCapability)
            {
                string capability = args.Get("capability", "");
                ActivateCapabilityRibbonTab(capability);
                try
                {
                    if(capability=="paragraph.write")
                    {
                        var target=OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(args.Get("args","{}"));
                        int paragraph=(int)target["paragraph"];
                        var doc=CapabilityArgs.ActiveWordDocument(_app);
                        if(paragraph>=1 && paragraph<=doc.Paragraphs.Count) doc.Paragraphs[paragraph].Range.Select();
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
                    if (int.TryParse(args.Get("paragraph", "0"), out paragraphIndex)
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

        private void ActivateCapabilityRibbonTab(string capability)
        {
            if (_ribbonUi == null || string.IsNullOrWhiteSpace(capability)) return;
            string tab = capability.StartsWith("review.", StringComparison.OrdinalIgnoreCase) ||
                         capability.StartsWith("comment.", StringComparison.OrdinalIgnoreCase)
                ? "TabReview"
                : capability.StartsWith("page.", StringComparison.OrdinalIgnoreCase) ||
                  capability.StartsWith("break.", StringComparison.OrdinalIgnoreCase)
                    ? "TabPageLayoutWord"
                    : capability.StartsWith("table.", StringComparison.OrdinalIgnoreCase) ||
                      capability.StartsWith("hyperlink.", StringComparison.OrdinalIgnoreCase) ||
                      capability.StartsWith("bookmark.", StringComparison.OrdinalIgnoreCase) ||
                      capability.StartsWith("field.", StringComparison.OrdinalIgnoreCase) ||
                      capability.StartsWith("footnote.", StringComparison.OrdinalIgnoreCase) ||
                      capability.StartsWith("endnote.", StringComparison.OrdinalIgnoreCase)
                        ? "TabInsert"
                        : "TabHome";
            try { _ribbonUi.ActivateTabMso(tab); } catch { }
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
            sb.AppendLine("Read a listed story with read_document_section {story,start,count}. This is direct Word object-model text, not a screenshot.");
            return sb.ToString();
        }

        public string ReadDocumentSection(ToolArguments args)
        {
            var doc = CapabilityArgs.ActiveWordDocument(_app);
            if (doc == null) throw new InvalidOperationException("No Word document is open.");

            string storyName = args.Get("story", "main");
            Word.Range story = ResolveStoryRange(doc, storyName);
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
                return "Word story=" + NormalizeStoryName(storyName) + " [" + start + "," + end + "); nextStart="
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

        private static Word.Range ResolveStoryRange(Word.Document doc, string storyName)
        {
            Word.WdStoryType type = StoryType(storyName);
            try
            {
                Word.Range range = doc.StoryRanges[type];
                if (range == null) throw new InvalidOperationException("Requested Word story is not present.");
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
        public WritePreview PrepareCapability(string argumentsJson)
        {
            var preview = WordCapabilityEngine.Prepare(_app, argumentsJson);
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
                string capability = ((string)root["capability"] ?? "").Trim().ToLowerInvariant();
                var args = root["args"] as Newtonsoft.Json.Linq.JObject;
                if (capability == "paragraph.write")
                {
                    var doc = CapabilityArgs.ActiveWordDocument(_app);
                    int index = args != null && args["paragraph"] != null
                        ? (int)args["paragraph"] : 0;
                    string after = args != null ? (string)args["text"] : null;
                    if (doc != null && index >= 1 && after != null)
                    {
                        if (index <= doc.Paragraphs.Count)
                        {
                            var range = doc.Paragraphs[index].Range;
                            string before = Agent.OfficePostconditions.WordText(range.Text ?? "");
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.WordRangeText,
                                WordStart = range.Start,
                                BeforeText = before,
                                AfterText = after,
                                Truncated = before.Length > 20000 || after.Length > 20000
                            };
                        }
                        else
                        {
                            // Append: the new paragraph starts at the
                            // final paragraph mark. Revert clears its
                            // text (guarded by exact after-text); the
                            // empty paragraph itself remains.
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.WordRangeText,
                                WordStart = Math.Max(0, doc.Content.End - 1),
                                BeforeText = "",
                                AfterText = after,
                                Truncated = after.Length > 20000
                            };
                        }
                    }
                }
                if ((capability == "document.template_letter" ||
                     capability == "document.template_minutes") && args != null)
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
                        preview.JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.WordRangeText,
                            WordStart = blank ? 0 :
                                Math.Max(0, doc.Content.End - 1),
                            BeforeText = "",
                            AfterText = after,
                            Truncated = after.Length > 20000 ||
                                doc.TrackRevisions || doc.Revisions.Count > 0
                        };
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
                    string after = (string)args["text"] ?? "";
                    var section = _app.Selection.Sections[1];
                    var target = doc == null ? null :
                        WordReviewCom.HeaderFooter(doc, section.Index, story);
                    if (target != null)
                    {
                        string before = WordReviewCom.TrimStoryText(
                            target.Range.Text ?? "");
                        preview.JournalSnapshot = new JournalSnapshot
                        {
                            Kind = JournalRevertKind.WordHeaderFooterText,
                            WordSectionIndex = section.Index,
                            WordStory = story,
                            BeforeText = before,
                            AfterText = after,
                            // Fields/shapes/tables/tracked revisions are
                            // not captured: keep the entry as evidence
                            // but offer no partial revert.
                            Truncated = WordReviewCom.HeaderFooterSnapshotBlocker(
                                doc, target.Range, before, after) != null
                        };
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
                    string find = (string)args["find"] ?? "";
                    string replace = (string)args["replace"] ?? "";
                    int length = doc == null ? 0 :
                        Math.Max(0, doc.Content.End - doc.Content.Start);
                    if (doc != null && length <= WordReview.MaxSimulatedChars &&
                        !doc.TrackRevisions && doc.Revisions.Count == 0 &&
                        doc.Fields.Count == 0)
                    {
                        var plan = WordReview.SimulateFindReplace(
                            doc.Content.Text ?? "", find, replace,
                            BoolArg(args, "matchCase"), BoolArg(args, "wholeWord"));
                        if (plan.Reversible)
                            preview.JournalSnapshot = new JournalSnapshot
                            {
                                Kind = JournalRevertKind.WordFindReplace,
                                BeforeText = find,
                                AfterText = replace,
                                WordOccurrences = plan.AfterPositions,
                                WordGuardHash = WordReview.GuardHash(plan.AfterText),
                                WordGuardLength = plan.AfterText.Length
                            };
                    }
                }
            }
            catch { /* targeting/snapshot is best-effort; preview still valid */ }
            return preview;
        }

        private static bool BoolArg(Newtonsoft.Json.Linq.JObject args, string key)
        {
            var token = args == null ? null : args[key];
            bool value;
            return token != null && bool.TryParse(token.ToString(), out value) && value;
        }

        /// <summary>Undo journal revert for Word rewrites: restore the before
        /// text only if the after text is still exactly in place, so a later
        /// user edit is never silently overwritten.</summary>
        public bool TryRevertChange(JournalEntry entry, out string error)
        {
            error = null;
            var snapshot = entry != null ? entry.Snapshot : null;
            if (snapshot == null || snapshot.Truncated ||
                (snapshot.Kind != JournalRevertKind.WordRangeText &&
                 snapshot.Kind != JournalRevertKind.WordHeaderFooterText &&
                 snapshot.Kind != JournalRevertKind.WordFindReplace))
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
            try
            {
                var doc = CapabilityArgs.ActiveWordDocument(_app);
                if (doc == null) { error = "No active Word document."; return false; }
                string after = snapshot.AfterText ?? "";
                var range = doc.Range(snapshot.WordStart, snapshot.WordStart + after.Length);
                string current = (range.Text ?? "").TrimEnd('\r', '\a');
                if (!string.Equals(current, after.TrimEnd('\r', '\a'), StringComparison.Ordinal))
                {
                    error = "The rewritten text has changed since OMNIX applied it; not reverting.";
                    return false;
                }
                Word.UndoRecord undo = null;
                try
                {
                    try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX journal revert"); } catch { undo = null; }
                    range.Text = snapshot.BeforeText ?? "";
                }
                finally { if (undo != null) { try { undo.EndCustomRecord(); } catch { } } }
                try { range.Select(); } catch { }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }
        /// <summary>Restore a header/footer's before text, only if the
        /// after text is still exactly in place in the same section/story
        /// and nothing unrestorable (field/shape/table/revision) has been
        /// added since — restoring Range.Text would destroy those.</summary>
        private bool TryRevertHeaderFooter(JournalSnapshot snapshot, out string error)
        {
            error = null;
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
                string current = WordReviewCom.TrimStoryText(target.Range.Text ?? "");
                if (!string.Equals(current,
                        WordReviewCom.TrimStoryText(snapshot.AfterText),
                        StringComparison.Ordinal))
                {
                    error = "The " + snapshot.WordStory +
                        " has changed since OMNIX applied it; not reverting.";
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
                Word.UndoRecord undo = null;
                try
                {
                    try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX journal revert"); } catch { undo = null; }
                    target.Range.Text = snapshot.BeforeText ?? "";
                }
                finally { if (undo != null) { try { undo.EndCustomRecord(); } catch { } } }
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
                foreach (int position in positions)
                {
                    if (position < 0 || position + replace.Length > current.Length ||
                        !string.Equals(current.Substring(position, replace.Length),
                            replace, StringComparison.Ordinal))
                    {
                        error = "A replaced occurrence no longer matches; not reverting.";
                        return false;
                    }
                }
                // Range offsets must address the same text the hash guard
                // proved; verify every occurrence through Word itself
                // before mutating any of them.
                int baseStart = doc.Content.Start;
                foreach (int position in positions)
                {
                    var probe = doc.Range(baseStart + position,
                        baseStart + position + replace.Length);
                    if (!string.Equals(probe.Text ?? "", replace, StringComparison.Ordinal))
                    {
                        error = "A replaced occurrence no longer matches; not reverting.";
                        return false;
                    }
                }
                Word.UndoRecord undo = null;
                try
                {
                    try { undo = _app.UndoRecord; if (undo != null) undo.StartCustomRecord("OMNIX journal revert"); } catch { undo = null; }
                    for (int i = positions.Count - 1; i >= 0; i--)
                        doc.Range(baseStart + positions[i],
                            baseStart + positions[i] + replace.Length).Text = find;
                }
                finally { if (undo != null) { try { undo.EndCustomRecord(); } catch { } } }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public void ApplyCapability(string argumentsJson)
        {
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

            return new WritePreview
            {
                ToolName = toolName,
                Title = "Word — rewrite selected text",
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
                JournalSnapshot = beforeFull == null ? null : new JournalSnapshot
                {
                    Kind = JournalRevertKind.WordRangeText,
                    WordStart = sel.Start,
                    BeforeText = beforeFull,
                    AfterText = after,
                    Truncated = beforeFull.Length > 20000 || after.Length > 20000
                }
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
            string text = args.Get("text", args.Get("value", "")) ?? "";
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
