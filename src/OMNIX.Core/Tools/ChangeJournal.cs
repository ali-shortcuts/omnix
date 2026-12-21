using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

namespace OMNIX.Core.Tools
{
    /// <summary>Review state of one journalled change (competitor pattern P3).</summary>
    public enum JournalState
    {
        /// <summary>Applied; waiting for the user's accept/reject.</summary>
        PendingReview = 0,
        Accepted = 1,
        /// <summary>Rejected and successfully reverted (that change only).</summary>
        Rejected = 2,
        /// <summary>Reject was attempted but the revert failed; change stands.</summary>
        RevertFailed = 3
    }

    /// <summary>How a journalled change can be reverted, if at all. Anything
    /// without a faithful before-snapshot is None: the UI then disables Reject
    /// and says why, instead of pretending an undo exists.</summary>
    public enum JournalRevertKind
    {
        None = 0,
        /// <summary>Restore captured Excel range cells (values/formulas/styles).</summary>
        ExcelRange = 1,
        /// <summary>Delete sheets this change created (table/database builds).</summary>
        ExcelNewSheets = 2,
        /// <summary>Replace the rewritten Word range text with the before text,
        /// only if the after text is still exactly in place.</summary>
        WordRangeText = 3,
        /// <summary>Restore a slide's speaker-notes text.</summary>
        PowerPointNotesText = 4,
        /// <summary>Delete the slide this change inserted (by slide id).</summary>
        PowerPointNewSlide = 5,
        /// <summary>Restore a shape's text (shape.text / table.cell_text).</summary>
        PowerPointShapeText = 6,
        /// <summary>Restore a section header/footer's text (header.set /
        /// footer.set / first-page variants), resolved by section index +
        /// story — never by main-story offset, which would hit body text.</summary>
        WordHeaderFooterText = 7,
        /// <summary>Undo a plain-text find/replace occurrence by occurrence,
        /// only when the whole main story still hashes to the expected
        /// after-text (WordReview.SimulateFindReplace).</summary>
        WordFindReplace = 8,
        /// <summary>Restore the changed fields of a shape (position, format,
        /// font, visibility, flip, hyperlink, table-cell format, ...),
        /// only if they still match the expected after-state.</summary>
        PowerPointShapeState = 9,
        /// <summary>Restore a table's dimensions and cell texts after an
        /// add/delete row/column, guarded by the expected after-state.</summary>
        PowerPointTableState = 10,
        /// <summary>Restore changed slide/presentation fields (layout,
        /// master background, background colour, hidden, slide size).</summary>
        PowerPointSlideState = 11,
        /// <summary>Delete the shape this change created (textbox, shape,
        /// table, line, connector, duplicate, picture, chart), identified
        /// by the stable shape id stamped after apply.</summary>
        PowerPointCreatedShape = 12
    }

    /// <summary>Captured PowerPoint shape state. Tri-state fields use
    /// -1 = unknown/unreadable, 0 = no, 1 = yes; an unknown value can
    /// never satisfy a revert guard. Colours are OLE values as invariant
    /// text ("" = none/unknown). Only the fields named in the snapshot's
    /// ChangedFields are guarded and restored.</summary>
    public sealed class JournalPptShapeState
    {
        public string Name;
        public double Left, Top, Width, Height, Rotation;
        public int Visible = -1, LockAspect = -1, ShadowVisible = -1;
        public int BulletVisible = -1, HorizontalFlip = -1, VerticalFlip = -1;
        public int LineVisible = -1, FillType = -1;
        public string FillColorOle, LineColorOle, FontColorOle;
        public double FillTransparency = -1, LineWeight = -1;
        public string FontName;
        public double FontSize = -1;
        public int Bold = -1, Italic = -1, Alignment = -1, AutoSize = -1;
        public double MarginLeft = -1, MarginRight = -1;
        public double MarginTop = -1, MarginBottom = -1;
        public int ZOrderPosition;
        public string HyperlinkAddress; // null = unknown, "" = none
        // Expansion lane (v0.1): alt text, text direction, picture crop
        // and chart-edit state. Same unknown conventions as above:
        // strings null = unknown ("" = none), tri-states -1 = unknown,
        // crop -1 = unknown, chart type/legend position 0 = unknown.
        public string AlternativeText;
        public int TextDirection = -1; // 0 = LTR, 1 = RTL
        public double CropLeft = -1, CropRight = -1;
        public double CropTop = -1, CropBottom = -1;
        public string ChartTitle;      // null = unknown, "" = no title
        public int ChartHasTitle = -1, ChartHasLegend = -1;
        public int ChartDataLabels = -1;
        public int ChartType;          // Office.XlChartType value
        public int ChartLegendPosition; // Office.XlLegendPosition value
    }

    /// <summary>Captured PowerPoint table state: dimensions, every cell
    /// text (row-major) and row heights / column widths, bounded by the
    /// adapter; over-cap tables are marked truncated, never partial.</summary>
    public sealed class JournalPptTableState
    {
        public int Rows, Columns;
        public List<string> CellTexts;
        public List<double> RowHeights;
        public List<double> ColumnWidths;
        // Table style flags (table.banding); -1 = unknown.
        public int HorzBanding = -1, VertBanding = -1;
        public int FirstRow = -1, LastRow = -1;
        public int FirstColumn = -1, LastColumn = -1;
    }

    /// <summary>Captured slide/presentation state for master-related
    /// changes. LayoutIndex is 1-based in the slide master's custom
    /// layouts (0 = unknown); DesignName records which master/theme the
    /// slide belonged to so a layout restore never crosses masters.</summary>
    public sealed class JournalPptSlideState
    {
        public string LayoutName;
        public int LayoutIndex;
        public string DesignName;
        public int FollowMasterBackground = -1;
        public int FollowMasterGraphics = -1;
        public int BackgroundFillType = -1;
        public string BackgroundColorOle;
        public int Hidden = -1;
        public double SlideWidth, SlideHeight;
        // Footer / slide-number / notes-direction state (expansion
        // lane); -1 = unknown, strings null = unknown ("" = none).
        public int FooterVisible = -1;
        public string FooterText;
        public int SlideNumberVisible = -1;
        public int NotesAlignment = -1;   // PpParagraphAlignment value
        public int NotesTextDirection = -1; // 0 = LTR, 1 = RTL
    }

    /// <summary>One captured Excel cell: value/formula plus the style subset
    /// OMNIX writes can change (number format, font, fill). Borders, merged
    /// areas, validation, conditional formatting and objects are NOT captured;
    /// a revert restores exactly what is stored here and nothing more.</summary>
    public sealed class JournalCellSnapshot
    {
        public int Row;                 // absolute, 1-based
        public int Col;                 // absolute, 1-based
        public string Kind;             // empty|text|number|bool|formula|error
        public string Value;            // formula text, or invariant value text
        public string NumberFormat;
        public string FontName;
        public double FontSize;         // 0 = unknown/mixed
        public int Bold;                // -1 unknown, 0 no, 1 yes
        public int Italic;              // -1 unknown, 0 no, 1 yes
        public string FontColorOle;     // "" = automatic/unknown
        public string FillColorOle;     // "" = no fill/unknown
    }

    /// <summary>Before-state captured at preview time (before anything was
    /// written), sufficient to revert this one change later.</summary>
    public sealed class JournalSnapshot
    {
        public JournalRevertKind Kind;
        public string Sheet;                       // ExcelRange
        public string Address;                     // ExcelRange, A1
        public List<JournalCellSnapshot> Cells;    // ExcelRange
        public List<string> Sheets;                // ExcelNewSheets
        public int WordStart;                      // WordRangeText, char offset
        public string BeforeText;                  // Word/PowerPoint text kinds
        public string AfterText;                   // WordRangeText guard
        public int SlideIndex;                     // PowerPoint kinds, 1-based at capture
        public int SlideId;                        // PowerPoint kinds, stable SlideID (0 = unknown)
        public string ShapeName;                   // PowerPointShapeText
        public int ShapeId;                        // PowerPointShapeText, stable shape id (0 = unknown)
        public int TableRow;                       // PowerPointShapeText, 0 = shape text
        public int TableColumn;
        public int WordSectionIndex;               // WordHeaderFooterText, 1-based at capture
        public string WordStory;                   // WordHeaderFooterText story name
        public List<int> WordOccurrences;          // WordFindReplace, starts in after-text
        public string WordGuardHash;               // WordFindReplace, SHA-256 of after-text
        public int WordGuardLength;                // WordFindReplace, after-text length
        public string CapabilityId;                // PowerPoint state kinds: guard flavour
        public List<string> ChangedFields;         // PowerPoint state kinds
        public JournalPptShapeState ShapeBefore;   // PowerPointShapeState
        public JournalPptShapeState ShapeAfter;    // expected after-state guard
        public JournalPptTableState TableBefore;   // PowerPointTableState
        public JournalPptTableState TableAfter;    // expected after-state guard
        public JournalPptSlideState SlideBefore;   // PowerPointSlideState
        public JournalPptSlideState SlideAfter;    // expected after-state guard
        public List<int> ExistingShapeIds;         // PowerPointCreatedShape, at preview
        /// <summary>True when the target exceeded the capture cap: the entry is
        /// journalled for review but must not offer a partial revert.</summary>
        public bool Truncated;

        /// <summary>The snapshot to store when the apply FAILED part-way.
        /// A failed apply may have mutated nothing (validation threw
        /// first) or almost everything (last COM call threw), so Reject
        /// is only safe when the revert itself verifies the after-state
        /// before touching anything:
        /// - WordRangeText / PowerPoint text kinds revert only when the
        ///   exact after-text is still in place (adapters enforce this;
        ///   a snapshot without AfterText cannot prove it, so it is
        ///   disabled here);
        /// - ExcelRange restores captured before-cells, which is a no-op
        ///   when nothing landed;
        /// - creation kinds (ExcelNewSheets / PowerPointNewSlide) are
        ///   NEVER safe after a failure: if creation threw because the
        ///   sheet/slide already existed, Reject would delete the user's
        ///   pre-existing sheet/slide. The one exception is a new slide
        ///   whose stable SlideId was captured from the slide this apply
        ///   actually inserted.
        /// Unsafe snapshots are kept as evidence but marked truncated so
        /// no revert is offered. The input is not mutated.</summary>
        public JournalSnapshot ForPartialFailure()
        {
            var copy = new JournalSnapshot
            {
                Kind = Kind, Sheet = Sheet, Address = Address,
                Cells = Cells, Sheets = Sheets, WordStart = WordStart,
                BeforeText = BeforeText, AfterText = AfterText,
                SlideIndex = SlideIndex, SlideId = SlideId,
                ShapeName = ShapeName, ShapeId = ShapeId,
                TableRow = TableRow, TableColumn = TableColumn,
                WordSectionIndex = WordSectionIndex, WordStory = WordStory,
                WordOccurrences = WordOccurrences,
                WordGuardHash = WordGuardHash, WordGuardLength = WordGuardLength,
                CapabilityId = CapabilityId, ChangedFields = ChangedFields,
                ShapeBefore = ShapeBefore, ShapeAfter = ShapeAfter,
                TableBefore = TableBefore, TableAfter = TableAfter,
                SlideBefore = SlideBefore, SlideAfter = SlideAfter,
                ExistingShapeIds = ExistingShapeIds,
                Truncated = Truncated
            };
            switch (Kind)
            {
                case JournalRevertKind.ExcelRange:
                    break;
                case JournalRevertKind.WordRangeText:
                case JournalRevertKind.WordHeaderFooterText:
                case JournalRevertKind.PowerPointNotesText:
                case JournalRevertKind.PowerPointShapeText:
                    if (AfterText == null) copy.Truncated = true;
                    break;
                case JournalRevertKind.WordFindReplace:
                    // The guard hash proves the exact after-state at revert
                    // time, so a partial apply (hash mismatch) refuses
                    // safely and a completed one reverts exactly.
                    if (AfterText == null || WordOccurrences == null ||
                        string.IsNullOrEmpty(WordGuardHash))
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.PowerPointNewSlide:
                    if (SlideId == 0) copy.Truncated = true;
                    break;
                case JournalRevertKind.PowerPointShapeState:
                    // Guarded like text: revert only when the changed
                    // fields still match the expected after-state, so a
                    // failed apply that landed nothing (or a later user
                    // edit) is never overwritten. Align/zorder have no
                    // exact expected value, so a partial failure there
                    // cannot prove the change landed: disable.
                    if (ShapeBefore == null || ShapeAfter == null ||
                        ChangedFields == null || ChangedFields.Count == 0 ||
                        CapabilityId == "shape.align" ||
                        CapabilityId == "shape.zorder")
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.PowerPointTableState:
                    if (TableBefore == null || TableAfter == null)
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.PowerPointSlideState:
                    if (SlideBefore == null || SlideAfter == null ||
                        ChangedFields == null || ChangedFields.Count == 0)
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.PowerPointCreatedShape:
                    // Same rule as a new slide: only the shape id stamped
                    // from the object this apply actually created is safe
                    // to delete after a partial failure.
                    if (ShapeId == 0) copy.Truncated = true;
                    break;
                default:
                    copy.Truncated = true;
                    break;
            }
            return copy;
        }
    }

    /// <summary>
    /// One applied write, journalled with its exact target citations and
    /// before/after text. Pure data; host adapters capture snapshots and
    /// perform reverts, the store persists entries, the UI renders
    /// accept/reject per entry.
    /// </summary>
    public sealed class JournalEntry
    {
        public string Id;
        public DateTime TimestampUtc;
        public string Host;             // Excel | Word | PowerPoint
        /// <summary>SHA-256 of the originating document's full name
        /// (path itself never stored). Revert refuses when the active
        /// document does not match, so Reject clicked after switching
        /// documents cannot restore/delete in the wrong file that
        /// happens to share a sheet/slide name. Null = legacy entry.</summary>
        public string DocumentKey;
        public string ToolName;
        public string CapabilityId;     // execute_office_capability only
        public string Title;
        public string TargetLabel;      // deterministic, e.g. «Sheet» A1:B2 / Slide 3
        public string Before;           // capped preview text
        public string After;            // capped preview text
        public List<CellCitation> Citations;
        public JournalSnapshot Snapshot;
        public JournalState State;
        public string RevertError;
        /// <summary>Set when the apply threw part-way through a COM write:
        /// some or all of the change may already be in the document. The
        /// entry stays reviewable (Accept keeps whatever landed, Reject
        /// reverts from the guarded snapshot) instead of vanishing with
        /// the exception, which is what happened before: a partial
        /// insert_slide / paragraph.write left no journal trace at all.</summary>
        public string PartialFailure;

        /// <summary>Stable document identity key: hash of the full name,
        /// case-insensitive like Windows paths. Null for no document.</summary>
        public static string DocumentKeyFor(string documentFullName)
        {
            if (string.IsNullOrWhiteSpace(documentFullName)) return null;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(
                    documentFullName.Trim().ToLowerInvariant()));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>True when a revert may run in the document named by
        /// <paramref name="activeDocumentFullName"/>: legacy entries
        /// without a key keep their old behaviour, keyed entries must
        /// match exactly.</summary>
        public bool MatchesDocument(string activeDocumentFullName)
        {
            if (string.IsNullOrEmpty(DocumentKey)) return true;
            string active = DocumentKeyFor(activeDocumentFullName);
            return active != null &&
                   string.Equals(active, DocumentKey, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsPartial
        {
            get { return !string.IsNullOrEmpty(PartialFailure); }
        }

        public bool Reversible
        {
            get
            {
                return Snapshot != null && !Snapshot.Truncated &&
                       Snapshot.Kind != JournalRevertKind.None;
            }
        }

        /// <summary>Accept is a review decision only; the change already stands.</summary>
        public bool Accept()
        {
            if (State == JournalState.Accepted) return true;
            if (State == JournalState.Rejected) return false;
            State = JournalState.Accepted;
            RevertError = null;
            return true;
        }

        /// <summary>Record a reject attempt's outcome. A failed revert keeps
        /// the entry reviewable (the user may fix the blocker and retry, or
        /// accept); a successful one is terminal.</summary>
        public void MarkRejected(bool reverted, string error)
        {
            // Accepted/Rejected are both terminal review decisions (Accept
            // already refuses after Rejected; keep the guard symmetric).
            if (State == JournalState.Rejected || State == JournalState.Accepted) return;
            if (reverted)
            {
                State = JournalState.Rejected;
                RevertError = null;
            }
            else
            {
                State = JournalState.RevertFailed;
                RevertError = ChangeJournalStore.Cap(error, 500);
            }
        }
    }

    /// <summary>
    /// Deterministic target derivation for general (non-database) writes:
    /// exact sheet/range, slide/shape or paragraph citations computed from the
    /// validated tool arguments — never from model prose. Adapters may refine
    /// these with live COM facts (resolved sheet/slide); this is the floor
    /// that guarantees every write preview/journal entry carries a target chip
    /// and a before/after diff line where the arguments name a target.
    /// </summary>
    public static class WriteTargeting
    {
        public sealed class Target
        {
            public string Label;
            public List<CellCitation> Citations = new List<CellCitation>();
        }

        public static Target Derive(string host, string toolName, string argumentsJson)
        {
            var target = new Target();
            JObject root;
            try { root = JObject.Parse(argumentsJson ?? "{}"); }
            catch { return target; }
            JObject args = root;
            string capability = null;
            if (toolName == ToolNames.ExecuteOfficeCapability)
            {
                // A non-string capability must not throw here: Derive runs
                // inside the write-preview path and a cast failure would
                // fail an otherwise valid previewed write.
                capability = Text(root, "capability");
                // Registry ids are lowercase and the engines normalize
                // case; targeting must agree or "Shape.Text" previews
                // with no slide/shape target and no journal snapshot.
                if (capability != null)
                    capability = capability.ToLowerInvariant();
                args = root["args"] as JObject ?? root;
            }
            string sheet = Text(args, "sheet");
            string address = Text(args, "address");
            if (string.IsNullOrEmpty(address)) address = Text(args, "range");

            if (!string.IsNullOrEmpty(address))
            {
                string label = string.IsNullOrEmpty(sheet)
                    ? address : CellCitation.FormatSheetRange(sheet, address, false);
                target.Label = label;
                if (!string.IsNullOrEmpty(sheet))
                    target.Citations.Add(new CellCitation
                    {
                        Sheet = sheet,
                        Address = address,
                        Label = capability ?? toolName,
                        Kind = CitationKind.GeneralTarget
                    });
                return target;
            }
            if (toolName == ToolNames.CreateDataTable || capability == "worksheet.add")
            {
                string name = toolName == ToolNames.CreateDataTable
                    ? Text(root, "sheet") : Text(args, "name");
                if (!string.IsNullOrEmpty(name))
                {
                    target.Label = CellCitation.FormatSheetRange(name, "A1", false);
                    target.Citations.Add(new CellCitation
                    {
                        Sheet = name, Address = "A1",
                        Label = capability ?? toolName,
                        Kind = CitationKind.GeneralTarget
                    });
                }
                return target;
            }
            if (!string.IsNullOrEmpty(sheet))
            {
                target.Label = CellCitation.FormatSheetRange(sheet, "A1", false);
                target.Citations.Add(new CellCitation
                {
                    Sheet = sheet, Address = "A1",
                    Label = capability ?? toolName,
                    Kind = CitationKind.GeneralTarget
                });
                return target;
            }
            string slide = Text(args, "slide");
            // insert_slide and the slide.add capability name the new
            // slide by insertion index, not by an existing slide number.
            if (toolName == ToolNames.InsertSlide || capability == "slide.add")
                slide = Text(args, "index");
            int slideNumber;
            if (!string.IsNullOrEmpty(slide) &&
                int.TryParse(slide, out slideNumber) && slideNumber > 0)
            {
                slide = slideNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string shape = Text(args, "shape");
                target.Label = "Slide " + slide +
                    (string.IsNullOrEmpty(shape) ? "" : " / " + shape);
                if (capability == "notes.set" || capability == "notes.clear" ||
                    capability == "notes.append" ||
                    capability == "notes.direction" ||
                    toolName == ToolNames.AddSpeakerNotes)
                    target.Label += " notes";
                else if (capability == "table.cell_text" ||
                         capability == "table.cell_format")
                {
                    string row = Text(args, "row"), column = Text(args, "column");
                    if (!string.IsNullOrEmpty(row) && !string.IsNullOrEmpty(column))
                        target.Label += " cell R" + row + "C" + column;
                }
                else if (capability == "slide.add" ||
                         toolName == ToolNames.InsertSlide)
                    target.Label += " (new)";
                target.Citations.Add(new CellCitation
                {
                    Sheet = target.Label, Address = null,
                    Label = capability ?? toolName,
                    Kind = CitationKind.GeneralTarget
                });
                return target;
            }
            string paragraph = Text(args, "paragraph");
            int paragraphNumber;
            if (!string.IsNullOrEmpty(paragraph) &&
                int.TryParse(paragraph, out paragraphNumber) && paragraphNumber > 0)
            {
                paragraph = paragraphNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
                target.Label = "¶" + paragraph;
                target.Citations.Add(new CellCitation
                {
                    Sheet = target.Label, Address = null,
                    Label = capability ?? toolName,
                    Kind = CitationKind.GeneralTarget
                });
                return target;
            }
            // Word/PowerPoint capabilities whose target is a story, the
            // selection, or the whole document/presentation: name that
            // scope honestly instead of showing the raw capability id as
            // if it were a location. No citation: these are not exact
            // navigable targets, and inventing one would be worse.
            string scope = ScopeLabel(host, capability, args);
            target.Label = scope ?? capability ?? toolName;
            return target;
        }

        private static string ScopeLabel(string host, string capability, JObject args)
        {
            if (capability == null) return null;
            switch (capability)
            {
                case "header.set":
                case "header.first_page":
                case "header.even_page":
                    return "Header (current section)";
                case "footer.set":
                case "footer.first_page":
                case "footer.even_page":
                    return "Footer (current section)";
                case "document.template_letter":
                    return "Document end (official letter template)";
                case "document.template_minutes":
                    return "Document end (meeting minutes template)";
                case "review.accept_one":
                    return "Tracked change (single revision)";
                case "review.reject_one":
                    return "Tracked change (single revision)";
                case "comment.delete_one":
                    return "Comment (single)";
                case "table.delete":
                    return "Table containing selection (delete)";
                case "style.modify":
                    string styleName = Text(args, "name");
                    return string.IsNullOrEmpty(styleName)
                        ? "Style" : "Style \"" + styleName + "\"";
                case "hyperlink.bookmark":
                    string bookmarkName = Text(args, "bookmark");
                    return string.IsNullOrEmpty(bookmarkName)
                        ? "Bookmark link" : "Bookmark \"" + bookmarkName + "\"";
                case "bookmark.add":
                case "bookmark.delete":
                    string bookmark = Text(args, "name");
                    return string.IsNullOrEmpty(bookmark)
                        ? "Bookmark" : "Bookmark \"" + bookmark + "\"";
                case "table.cell_text":
                case "table.cell_shading":
                case "table.cell_alignment":
                    if (host == "Word")
                    {
                        string row = Text(args, "row"), column = Text(args, "column");
                        return !string.IsNullOrEmpty(row) && !string.IsNullOrEmpty(column)
                            ? "Table cell R" + row + "C" + column + " (current table)"
                            : "Table cell (current table)";
                    }
                    return null;
                case "text.find_replace":
                    return "Document (find/replace, main story)";
                case "review.accept_all":
                    return "Document (accept all revisions)";
                case "review.reject_all":
                    return "Document (reject all revisions)";
                case "review.accept_selection":
                    return "Selection (accept revisions)";
                case "review.reject_selection":
                    return "Selection (reject revisions)";
                case "review.track_changes":
                    return "Document (track changes on/off)";
                case "comment.delete_all":
                    return "Document (all comments)";
                case "toc.insert":
                case "toc.update":
                    return "Document (table of contents)";
                case "fields.update":
                    return "Document (all fields)";
                case "presentation.size":
                    return "Presentation (slide size)";
                case "section.add":
                    return "Presentation (new section)";
                case "section.rename":
                    return "Presentation (section rename)";
                case "section.delete":
                    return "Presentation (section header delete)";
                case "transition.apply_all":
                    return "Presentation (transition on every slide)";
            }
            if (capability.StartsWith("selection.", StringComparison.Ordinal) ||
                capability.StartsWith("text.insert_", StringComparison.Ordinal) ||
                capability.StartsWith("table.", StringComparison.Ordinal) && host == "Word" ||
                capability.StartsWith("break.", StringComparison.Ordinal) ||
                capability == "comment.add" || capability == "hyperlink.add" && host == "Word" ||
                capability == "field.insert" || capability == "footnote.add" || capability == "footnote.delete" || capability == "endnote.delete" ||
                capability == "endnote.add" || capability == "picture.insert" && host == "Word" ||
                capability == "textbox.add" || capability == "caption.insert" ||
                capability.StartsWith("content_control.", StringComparison.Ordinal))
                return "Selection";
            if (capability.StartsWith("page.", StringComparison.Ordinal))
                return host == "Word" ? "Section (page setup)" : null;
            return null;
        }

        private static string Text(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            // Only scalar values can name a target; an object/array here is
            // malformed model output, not a sheet/slide name.
            if (token.Type != JTokenType.String &&
                token.Type != JTokenType.Integer &&
                token.Type != JTokenType.Float) return null;
            string value = token.ToString().Trim();
            return value.Length == 0 ? null : value;
        }
    }

    /// <summary>
    /// Persistent undo journal: %LOCALAPPDATA%\OMNIX\journal\changes.dat,
    /// DPAPI-protected for the current Windows user where available (the
    /// journal holds before-values from the user's documents, so it gets the
    /// same treatment as chat history; plaintext JSON only off-Windows, which
    /// is the test environment). Caps: at most <see cref="MaxEntries"/>
    /// entries, entries older than <see cref="MaxAgeDays"/> days dropped,
    /// before/after text and snapshot sizes capped per entry, whole file
    /// capped by dropping oldest decided entries first. Local only; never
    /// uploaded, never part of the anonymized learning pack.
    /// </summary>
    public sealed class ChangeJournalStore
    {
        public const int MaxEntries = 200;
        public const int MaxAgeDays = 90;
        public const int MaxSnapshotCells = 2000;
        public const int MaxBeforeAfterChars = 4000;
        public const int MaxCellValueChars = 4000;
        private const long MaxFileBytes = 4L * 1024 * 1024;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OMNIXJ01");
        private static readonly object Gate = new object();
        private static ChangeJournalStore _default;

        private readonly string _path;

        public ChangeJournalStore(string path) { _path = path; }

        public static ChangeJournalStore Default
        {
            get
            {
                lock (Gate)
                {
                    if (_default == null)
                    {
                        string dir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "OMNIX", "journal");
                        _default = new ChangeJournalStore(Path.Combine(dir, "changes.dat"));
                    }
                    return _default;
                }
            }
        }

        public static string Cap(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (max <= 0) return "…";
            if (text.Length <= max) return text;
            int cut = max;
            // Never leave a lone high surrogate at the cut (broken JSON/UI).
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut) + "…";
        }

        /// <summary>Normalize an entry for storage: ids, timestamps, caps.
        /// An over-cap snapshot is kept as evidence but marked truncated so
        /// no partial revert is ever offered.</summary>
        public static JournalEntry Prepare(JournalEntry entry)
        {
            if (entry == null) return null;
            if (string.IsNullOrEmpty(entry.Id))
                entry.Id = Guid.NewGuid().ToString("N");
            if (entry.TimestampUtc == default(DateTime))
                entry.TimestampUtc = DateTime.UtcNow;
            entry.Before = Cap(entry.Before, MaxBeforeAfterChars);
            entry.After = Cap(entry.After, MaxBeforeAfterChars);
            entry.DocumentKey = Cap(entry.DocumentKey, 128);
            entry.Title = Cap(entry.Title, 300);
            entry.TargetLabel = Cap(entry.TargetLabel, 300);
            entry.PartialFailure = Cap(entry.PartialFailure, 500);
            entry.RevertError = Cap(entry.RevertError, 500);
            if (entry.Citations != null && entry.Citations.Count > 60)
                entry.Citations = entry.Citations.Take(60).ToList();
            var snapshot = entry.Snapshot;
            if (snapshot != null)
            {
                if (snapshot.Cells != null)
                {
                    if (snapshot.Cells.Count > MaxSnapshotCells)
                    {
                        snapshot.Truncated = true;
                        snapshot.Cells = snapshot.Cells.Take(MaxSnapshotCells).ToList();
                    }
                    foreach (var cell in snapshot.Cells)
                        if (cell != null)
                        {
                            // A capped cell value is a partial snapshot:
                            // reverting it would restore truncated text/a
                            // broken formula, so it must disable Reject
                            // exactly like the cell-count cap does.
                            if (cell.Value != null && cell.Value.Length > MaxCellValueChars)
                                snapshot.Truncated = true;
                            cell.Value = Cap(cell.Value, MaxCellValueChars);
                        }
                }
                if ((snapshot.BeforeText != null && snapshot.BeforeText.Length > 20000) ||
                    (snapshot.AfterText != null && snapshot.AfterText.Length > 20000))
                    snapshot.Truncated = true;
                snapshot.BeforeText = Cap(snapshot.BeforeText, 20000);
                snapshot.AfterText = Cap(snapshot.AfterText, 20000);
                if (snapshot.Sheets != null && snapshot.Sheets.Count > 40)
                {
                    snapshot.Truncated = true;
                    snapshot.Sheets = snapshot.Sheets.Take(40).ToList();
                }
                if (snapshot.WordOccurrences != null &&
                    snapshot.WordOccurrences.Count > WordReview.MaxSnapshotMatches)
                {
                    snapshot.Truncated = true;
                    snapshot.WordOccurrences = snapshot.WordOccurrences
                        .Take(WordReview.MaxSnapshotMatches).ToList();
                }
                snapshot.WordStory = Cap(snapshot.WordStory, 40);
                snapshot.WordGuardHash = Cap(snapshot.WordGuardHash, 128);
                // PowerPoint state snapshots: an over-cap table (cells or
                // total text) is evidence only, never a partial restore.
                foreach (var table in new[] { snapshot.TableBefore, snapshot.TableAfter })
                {
                    if (table == null) continue;
                    if ((table.RowHeights != null && table.RowHeights.Count > 400) ||
                        (table.ColumnWidths != null && table.ColumnWidths.Count > 400))
                        snapshot.Truncated = true;
                    if (table.CellTexts == null) continue;
                    if (table.CellTexts.Count > 400 ||
                        table.CellTexts.Sum(t => t == null ? 0 : t.Length) > 20000)
                        snapshot.Truncated = true;
                }
                if (snapshot.ExistingShapeIds != null &&
                    snapshot.ExistingShapeIds.Count > 2000)
                {
                    snapshot.Truncated = true;
                    snapshot.ExistingShapeIds =
                        snapshot.ExistingShapeIds.Take(2000).ToList();
                }
                if (snapshot.ChangedFields != null &&
                    snapshot.ChangedFields.Count > 32)
                    snapshot.Truncated = true;
            }
            return entry;
        }

        /// <summary>Append one applied change and persist. Best-effort: a
        /// journal failure must never fail the write that already happened,
        /// so IO errors are swallowed and reported by the return value.</summary>
        public bool Append(JournalEntry entry)
        {
            if (entry == null) return false;
            lock (Gate)
            {
                try
                {
                    var entries = LoadLocked();
                    entries.Add(Prepare(entry));
                    SaveLocked(ApplyCaps(entries, DateTime.UtcNow));
                    return true;
                }
                catch { return false; }
            }
        }

        /// <summary>Persist a review-state change for an existing entry.</summary>
        public bool UpdateState(JournalEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id)) return false;
            lock (Gate)
            {
                try
                {
                    var entries = LoadLocked();
                    int index = entries.FindIndex(e => e.Id == entry.Id);
                    if (index < 0) entries.Add(Prepare(entry));
                    else entries[index] = Prepare(entry);
                    SaveLocked(ApplyCaps(entries, DateTime.UtcNow));
                    return true;
                }
                catch { return false; }
            }
        }

        public List<JournalEntry> Load()
        {
            lock (Gate)
            {
                try { return ApplyCaps(LoadLocked(), DateTime.UtcNow); }
                catch { return new List<JournalEntry>(); }
            }
        }

        /// <summary>Age + count caps. When over the count cap, oldest decided
        /// (accepted/rejected) entries go first so pending review survives.</summary>
        public static List<JournalEntry> ApplyCaps(List<JournalEntry> entries, DateTime nowUtc)
        {
            if (entries == null) return new List<JournalEntry>();
            var kept = entries
                // Future-dated entries (clock moved back, tampered file)
                // would otherwise never age out: allow a day of skew.
                .Where(e => e != null && (nowUtc - e.TimestampUtc).TotalDays <= MaxAgeDays
                            && (e.TimestampUtc - nowUtc).TotalDays <= 1)
                .OrderBy(e => e.TimestampUtc)
                .ToList();
            while (kept.Count > MaxEntries)
            {
                int decided = kept.FindIndex(e =>
                    e.State == JournalState.Accepted || e.State == JournalState.Rejected);
                kept.RemoveAt(decided >= 0 ? decided : 0);
            }
            return kept;
        }

        private List<JournalEntry> LoadLocked()
        {
            if (!File.Exists(_path)) return new List<JournalEntry>();
            // Bounded read: a corrupt/foreign huge file must not OOM the
            // add-in on every append. Saves cap at MaxFileBytes, so
            // anything far beyond that is not a journal we wrote.
            if (new FileInfo(_path).Length > MaxFileBytes * 4)
                return new List<JournalEntry>();
            byte[] raw = File.ReadAllBytes(_path);
            if (raw.Length == 0) return new List<JournalEntry>();
            string json;
            if (StartsWith(raw, Magic))
            {
                byte[] plain = Dpapi.Unprotect(raw.Skip(Magic.Length).ToArray());
                if (plain == null) return new List<JournalEntry>();
                json = Encoding.UTF8.GetString(plain);
            }
            else if (Dpapi.IsWindows)
                // Save refuses plaintext on Windows; Load must too, or a
                // planted plaintext journal (fake entries offering to
                // delete sheets/slides on Reject) bypasses DPAPI entirely.
                return new List<JournalEntry>();
            else json = Encoding.UTF8.GetString(raw);
            var entries = JsonConvert.DeserializeObject<List<JournalEntry>>(json);
            return entries ?? new List<JournalEntry>();
        }

        private void SaveLocked(List<JournalEntry> entries)
        {
            // Whole-file cap: shrink by dropping oldest decided, then oldest.
            string json = JsonConvert.SerializeObject(entries);
            while (Encoding.UTF8.GetByteCount(json) > MaxFileBytes && entries.Count > 1)
            {
                int decided = entries.FindIndex(e =>
                    e.State == JournalState.Accepted || e.State == JournalState.Rejected);
                entries.RemoveAt(decided >= 0 ? decided : 0);
                json = JsonConvert.SerializeObject(entries);
            }
            byte[] plain = Encoding.UTF8.GetBytes(json);
            byte[] payload = plain;
            byte[] protectedBytes = Dpapi.Protect(plain);
            if (protectedBytes != null)
                payload = Magic.Concat(protectedBytes).ToArray();
            else if (Dpapi.IsWindows)
                // DPAPI failed on Windows: the journal holds before-values
                // from user documents and must never silently fall back
                // to plaintext. Append/UpdateState report the failure.
                throw new IOException("DPAPI protection unavailable; journal not written in plaintext.");

            string dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, payload);
            if (File.Exists(_path)) File.Replace(tmp, _path, null);
            else File.Move(tmp, _path);
        }

        private static bool StartsWith(byte[] raw, byte[] prefix)
        {
            if (raw.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (raw[i] != prefix[i]) return false;
            return true;
        }

        /// <summary>Current-user DPAPI via crypt32 P/Invoke so the pure-logic
        /// test build (net8, any OS) compiles the same file; off-Windows it
        /// returns null and the store falls back to plain JSON (tests only —
        /// real installs are Windows/Office by definition).</summary>
        private static class Dpapi
        {
            private static readonly byte[] Entropy =
                Encoding.UTF8.GetBytes("OMNIX::journal::v1::DPAPI");

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct DataBlob
            {
                public int Size;
                public IntPtr Data;
            }

            [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool CryptProtectData(
                ref DataBlob dataIn, string description, ref DataBlob entropy,
                IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

            [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool CryptUnprotectData(
                ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
                IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

            [DllImport("kernel32.dll")]
            private static extern IntPtr LocalFree(IntPtr memory);

            private const int CryptProtectUiForbidden = 0x1;

            internal static bool IsWindows
            {
                get
                {
                    return Environment.OSVersion.Platform == PlatformID.Win32NT ||
                           Environment.OSVersion.Platform == PlatformID.Win32Windows;
                }
            }

            public static byte[] Protect(byte[] plain)
            {
                return Crypt(plain, true);
            }

            public static byte[] Unprotect(byte[] cipher)
            {
                return Crypt(cipher, false);
            }

            private static byte[] Crypt(byte[] input, bool protect)
            {
                if (!IsWindows || input == null) return null;
                var inBlob = new DataBlob();
                var entropyBlob = new DataBlob();
                var outBlob = new DataBlob();
                try
                {
                    inBlob.Data = Marshal.AllocHGlobal(Math.Max(1, input.Length));
                    inBlob.Size = input.Length;
                    Marshal.Copy(input, 0, inBlob.Data, input.Length);
                    entropyBlob.Data = Marshal.AllocHGlobal(Entropy.Length);
                    entropyBlob.Size = Entropy.Length;
                    Marshal.Copy(Entropy, 0, entropyBlob.Data, Entropy.Length);
                    bool ok = protect
                        ? CryptProtectData(ref inBlob, "OMNIX change journal",
                            ref entropyBlob, IntPtr.Zero, IntPtr.Zero,
                            CryptProtectUiForbidden, ref outBlob)
                        : CryptUnprotectData(ref inBlob, IntPtr.Zero,
                            ref entropyBlob, IntPtr.Zero, IntPtr.Zero,
                            CryptProtectUiForbidden, ref outBlob);
                    if (!ok || outBlob.Data == IntPtr.Zero) return null;
                    var result = new byte[outBlob.Size];
                    Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                    return result;
                }
                catch { return null; }
                finally
                {
                    if (inBlob.Data != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.Data);
                    if (entropyBlob.Data != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlob.Data);
                    if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
                }
            }
        }
    }
}
