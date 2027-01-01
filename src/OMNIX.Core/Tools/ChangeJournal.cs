using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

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
        PowerPointCreatedShape = 12,
        /// <summary>Recreate a deleted Word bookmark at its captured
        /// range, only while the bookmark is still absent and the
        /// whole main-story text still hashes to the capture-time
        /// text (deleting a bookmark changes no text, so any later
        /// edit refuses instead of re-anchoring at stale offsets).</summary>
        WordBookmark = 15,
        /// <summary>Restore an Excel worksheet shape's text
        /// (shape.text), identified by sheet + stable shape id and
        /// guarded by the exact after-text. Its args carry no cell
        /// address, so the range snapshot never captured it and
        /// Reject was silently unavailable.</summary>
        ExcelShapeText = 13,
        /// <summary>Move the slide (by stable SlideID) back to its
        /// before index, only while it still sits at the after
        /// index (or never moved). New kind 14 (2026-12-24);
        /// 0..13 unchanged for stored journals.</summary>
        PowerPointSlideMove = 14
    }

    /// <summary>Excel range capabilities whose whole effect is the
    /// destination cells' values, so a cell snapshot can honestly
    /// revert them. Anything else (sort, merge, delete rows…)
    /// snapshots as truncated evidence, never a partial restore
    /// reported as success.</summary>
    public static class JournalSnapshotPolicy
    {
        private static readonly HashSet<string> ExcelRangeReversibleIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "range.clear_contents",
                "range.fill_down", "range.fill_right",
                "range.fill_up", "range.fill_left",
                "range.fill_blanks", "range.fill_series",
                "range.find_replace",
                "range.copy_values",
                "range.change_case", "range.trim_text",
                "range.normalize_digits"
            };

        public static bool ExcelRangeReversible(string capabilityId)
        {
            return capabilityId != null &&
                   ExcelRangeReversibleIds.Contains(capabilityId.Trim());
        }
    }

    /// <summary>One shared pure target resolution for the Excel journal
    /// snapshot, mirroring the capability engine's parsing exactly:
    /// capability trimmed/lowercased, args wrapper required (flattened
    /// root args are NOT executed by the engine), sheet trimmed and
    /// number-coerced, addresses digit-normalized (Persian/Arabic),
    /// destination honoured only for capabilities that actually write
    /// one (a stray destinationAddress on fill_down must not retarget
    /// the snapshot/guard away from the filled range).</summary>
    public sealed class ExcelJournalTarget
    {
        public string Capability;
        public string Sheet;
        public string Address;
        public string SourceSheet;
        public string SourceAddress;
        public string NewSheetName;

        private static readonly HashSet<string> DestinationIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "range.copy", "range.copy_values", "range.transpose",
                "pivot.create"
            };

        private static string Text(JObject a, string key)
        {
            var t = a == null ? null : a[key];
            if (t == null || t.Type == JTokenType.Null) return null;
            if (t.Type == JTokenType.Object || t.Type == JTokenType.Array)
                return null;
            return t.ToString();
        }

        private static string AddressOf(JObject a, params string[] keys)
        {
            foreach (string key in keys)
            {
                string raw = Text(a, key);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string ad = OMNIX.Core.Context.HostGuards
                    .NormalizeNumericText(raw.Trim());
                return OMNIX.Core.Context.HostGuards
                    .IsUnqualifiedRangeAddress(ad) ? ad : null;
            }
            return null;
        }

        public static ExcelJournalTarget Resolve(JObject root)
        {
            var target = new ExcelJournalTarget();
            if (root == null) return target;
            target.Capability = (Text(root, "capability") ?? "")
                .Trim().ToLowerInvariant();
            var a = root["args"] as JObject;
            if (a == null) return target;
            if (target.Capability == "worksheet.add")
            {
                string name = Text(a, "name");
                target.NewSheetName = string.IsNullOrWhiteSpace(name)
                    ? null : name.Trim();
                return target;
            }
            bool destination = DestinationIds.Contains(target.Capability);
            target.SourceSheet = (Text(a, "sheet") ?? "").Trim();
            target.SourceAddress = AddressOf(a, "address", "range");
            if (destination)
            {
                target.Address = AddressOf(a, "destinationAddress");
                string ds = Text(a, "destinationSheet");
                target.Sheet = string.IsNullOrWhiteSpace(ds)
                    ? target.SourceSheet : ds.Trim();
            }
            else
            {
                target.Address = target.SourceAddress;
                target.Sheet = target.SourceSheet;
            }
            return target;
        }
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
        public string FontNameComplexScript; // Persian/Arabic runs
        public double FontSize = -1;
        public int Bold = -1, Italic = -1, Alignment = -1, AutoSize = -1;
        public double MarginLeft = -1, MarginRight = -1;
        public double MarginTop = -1, MarginBottom = -1;
        public int ZOrderPosition;
        public string HyperlinkAddress; // null = unknown, "" = none
        // Expansion lane (v0.2): alt text, text direction, picture crop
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
        // Uniform Font2/ParagraphFormat2 particles (db0537d27),
        // encoded by PowerPointFidelity.RichTextFormatEncode;
        // null = not captured / mixed / unreadable (never guessed).
        public string RichTextFormat;
        // Shape shadow + line particles (db0837d27): only
        // ShadowVisible / line visible+colour+weight were
        // journalled, so custom shadow/dash/style/back/
        // transparency state was guard- and restore-blind.
        // Enums -1 = unknown, doubles -1 = unknown (offsets
        // are nullable: they may legitimately be negative,
        // and NaN would corrupt the journal JSON).
        public int ShadowType = -1, ShadowStyle = -1;
        public string ShadowColorOle;
        public double ShadowBlur = -1, ShadowSize = -1;
        public double? ShadowOffsetX;
        public double? ShadowOffsetY;
        public double ShadowTransparency = -1;
        public int ShadowRotateWithShape = -1;
        public int LineDashStyle = -1, LineStyle = -1;
        public string LineBackColorOle;
        public double LineTransparency = -1;
        // Fill back/theme + line arrowheads + ThreeD
        // (db0907d27): a fill colour write normalises the
        // theme link and back colour, a line write can
        // normalise arrowheads, and ThreeD was fingerprint-
        // only. Enums -1 = unknown (theme 0 = not a theme
        // colour); tint/brightness nullable (may be
        // negative / legitimately 0, NaN corrupts JSON).
        public string FillBackColorOle;
        public int FillForeThemeColor = -1;
        public double? FillForeTintAndShade;
        public double? FillForeBrightness;
        public int FillBackThemeColor = -1;
        public double? FillBackTintAndShade;
        public double? FillBackBrightness;
        public int LineBeginArrowStyle = -1;
        public int LineBeginArrowLength = -1;
        public int LineBeginArrowWidth = -1;
        public int LineEndArrowStyle = -1;
        public int LineEndArrowLength = -1;
        public int LineEndArrowWidth = -1;
        public int ThreeDVisible = -1;
        public int ThreeDBevelTopType = -1;
        public int ThreeDBevelBottomType = -1;
        public double? ThreeDDepth;
        public string ThreeDExtrusionColorOle;
        public string ThreeDContourColorOle;
        public int ThreeDPresetMaterial = -1;
        public double? ThreeDRotationX;
        public double? ThreeDRotationY;
        public double? ThreeDRotationZ;
        // Line cap/join + shape glow/reflection/soft-edge
        // (db0937d27): slide-fingerprinted but journal-blind.
        // Enums/doubles -1 = unknown; reflection offset is
        // nullable (may legitimately be 0).
        public int LineCap = -1, LineJoin = -1;
        public double GlowRadius = -1;
        public string GlowColorOle;
        public double GlowTransparency = -1;
        public int ReflectionType = -1;
        public double ReflectionSize = -1;
        public double ReflectionTransparency = -1;
        public double? ReflectionOffset;
        public double ReflectionBlur = -1;
        public double SoftEdgeRadius = -1;
        // Line/font theme + text-frame + ThreeD extra +
        // title/decorative (db1007d27): fingerprinted or
        // fill-parity particles that were journal-blind.
        // Theme enums -1 = unknown (0 = not theme);
        // tint/brightness nullable like the fill set.
        public int LineForeThemeColor = -1;
        public double? LineForeTintAndShade;
        public double? LineForeBrightness;
        public int LineBackThemeColor = -1;
        public double? LineBackTintAndShade;
        public double? LineBackBrightness;
        public int FontThemeColor = -1;
        public double? FontTintAndShade;
        public double? FontBrightness;
        public int TextOrientation = -1;
        public int TextVerticalAnchor = -1;
        public int TextWordWrap = -1;
        public int TextColumnCount = -1;
        public double TextColumnSpacing = -1;
        public double? ThreeDBevelTopDepth;
        public double? ThreeDBevelTopInset;
        public double? ThreeDBevelBottomDepth;
        public double? ThreeDBevelBottomInset;
        public double? ThreeDContourWidth;
        public int ThreeDExtrusionColorType = -1;
        public int ThreeDPresetCamera = -1;
        public int ThreeDPresetLighting = -1;
        public int ThreeDPresetLightingDirection = -1;
        public int ThreeDPresetExtrusionDirection = -1;
        public int ThreeDProjectText = -1;
        public int ThreeDPerspective = -1;
        public double? ThreeDFieldOfView;
        public double? ThreeDLightingAngle;
        public double? ThreeDZ;
        public string ShapeTitle; // alt-text title (string in PIA 15, not tri-state)
        public int ShapeDecorative = -1;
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
        public List<JournalCellSnapshot> Cells;    // ExcelRange before-cells
        /// <summary>ExcelRange after-cells stamped after apply (or
        /// derived from the previewed args): Reject verifies the live
        /// cells still match the after-state (or the untouched
        /// before-state) before restoring, so a later user edit is
        /// never silently erased. Null = legacy entry.</summary>
        public List<JournalCellSnapshot> AfterCells;
        public List<string> Sheets;                // ExcelNewSheets
        /// <summary>Hidden defined-name markers stamped into the
        /// workbook when each created sheet was made, parallel to
        /// Sheets. Name-only identity let Reject delete a user's own
        /// sheet recreated under a created name; the marker's
        /// RefersTo follows renames and dies (#REF!) on delete, so a
        /// recreated sheet never carries it. Null = legacy entry.</summary>
        public List<string> SheetMarkers;
        /// <summary>SHA-256 of each created sheet's content, parallel
        /// to Sheets, stamped after apply. The marker proves OMNIX
        /// created the sheet; without this hash Reject deleted the
        /// user's own rows entered on it days later. Null = legacy
        /// entry (evidence-only).</summary>
        public List<string> SheetContentHashes;
        public int WordStart;                      // WordRangeText, char offset
        public string BeforeText;                  // Word/PowerPoint text kinds
        public string AfterText;                   // WordRangeText guard
        public int SlideIndex;                     // PowerPoint kinds, 1-based at capture
        public int SlideMoveToIndex;               // PowerPointSlideMove after index
        public int SlideId;                        // PowerPoint kinds, stable SlideID (0 = unknown)
        public string ShapeName;                   // PowerPointShapeText
        public int ShapeId;                        // PowerPointShapeText, stable shape id (0 = unknown)
        public int TableRow;                       // PowerPointShapeText, 0 = shape text
        public int TableColumn;
        public int WordSectionIndex;               // WordHeaderFooterText, 1-based at capture
        public int WordSectionCount;               // WordHeaderFooterText, sections at capture (0 = legacy)
        public string WordSectionFingerprint;      // WordHeaderFooterText, page-setup identity (null = legacy)
        // WordRangeText paragraph before-format (paragraph.write also
        // restyles: style/font/alignment/spacing). Without these the
        // revert restored text into the NEW format and claimed success.
        public bool HasWordParaState;
        public string WordParaStyle;
        public int WordParaAlignment;              // WdParagraphAlignment
        public int WordParaReadingOrder;           // WdReadingOrder
        public double WordParaSpaceAfter;
        public double WordParaLineSpacing;
        public int WordParaLineSpacingRule;        // WdLineSpacing
        public double WordParaFontSize;
        public int WordParaFontBold;               // -1/0, other = mixed/unknown
        public string WordParaFontName;
        // Complex-script (Bi) font: Dari paragraphs normally carry
        // a different Bi font/size/weight than Latin (B Nazanin
        // 14 bold vs Calibri 11). Capturing Latin only made
        // Reject overwrite the Bi side with Latin values.
        public double WordParaFontSizeBi;
        public int WordParaFontBoldBi;             // -1/0, other = mixed/unknown
        public string WordParaFontNameBi;
        public int WordParaFontColorOle;           // WdColor value
        /// <summary>Signature of the paragraph format OMNIX left
        /// behind, stamped after apply. Reject restores the BEFORE
        /// format, so without this guard a user's later reformat
        /// (same text) was silently clobbered. Null = legacy entry
        /// (text guard only).</summary>
        public string WordAfterParaState;
        public string WordStory;                   // WordHeaderFooterText story name
        public string WordAnchorBefore;            // WordRangeText surrounding anchor
        public string WordAnchorAfter;
        public int WordHeaderLinkToPrevious = -1;  // -1 unknown (legacy), 0/1 captured
        public bool HasWordParaSpaceBefore;
        public double WordParaSpaceBefore;
        /// <summary>Capture verified the before header/footer was
        /// single-paragraph uniform format (HeaderFooterSnapshot-
        /// Blocker null), so restoring plain BeforeText is faithful.
        /// Pre-fix entries recorded text only: a mixed-format
        /// original was flattened at apply and revert, checking
        /// the now-uniform range, could not detect it. False =
        /// legacy/unverified, evidence-only.</summary>
        public bool WordHeaderFooterFormatVerified;
        /// <summary>Encoded uniform before-format particles
        /// (WordReview.HeaderFooterFormatEncode, db0507d27):
        /// a uniform-but-rich header (all bold/red/underlined/
        /// centred) captured as text only came back from
        /// Reject in the after-format. Null = not captured
        /// (legacy), evidence-only.</summary>
        public string WordHeaderFooterBeforeFormat;
        /// <summary>Encoded uniform format OMNIX left behind,
        /// stamped right after apply. Reject guards on it, so
        /// a user's later reformat (same text) is never
        /// clobbered by restoring the before-format.</summary>
        public string WordHeaderFooterAfterFormat;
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
        public string BookmarkName;                // WordBookmark
        public int WordEnd;                        // WordBookmark range end
        /// <summary>SHA-256 of the created slide/shape content,
        /// stamped after apply. Reject deletes by stable id, so
        /// without this guard a user's later edits on the created
        /// slide/shape were silently deleted with it. Null =
        /// legacy entry (id guard only).</summary>
        public string PptCreatedContentHash;
        /// <summary>True when the target exceeded the capture cap: the entry is
        /// journalled for review but must not offer a partial revert.</summary>
        public bool Truncated;

        /// <summary>Deterministic hidden defined-name marker for a
        /// sheet OMNIX creates (see SheetMarkers).</summary>
        public static string SheetMarkerName(string sheetName)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(
                    (sheetName ?? "").Trim().ToLowerInvariant()));
                var sb = new StringBuilder("__OMNIX_CREATED_");
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static List<string> SheetMarkersFor(List<string> sheets)
        {
            return sheets == null ? null
                : sheets.Select(SheetMarkerName).ToList();
        }

        /// <summary>SHA-256 over ordered content signature lines
        /// (created-sheet guard). Order-sensitive: the same lines in
        /// another arrangement are different content.</summary>
        public static string ContentHashOf(IEnumerable<string> lines)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var sb = new StringBuilder();
                foreach (string line in lines ?? new string[0])
                    sb.Append(line ?? "").Append('\n');
                byte[] hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(sb.ToString()));
                var hex = new StringBuilder();
                foreach (byte b in hash) hex.Append(b.ToString("x2"));
                return hex.ToString();
            }
        }

        /// <summary>True when a defined-name RefersTo points at exactly
        /// this sheet (='Data'!$A$1 / =Data!$A$1, '' unquoted). The old
        /// substring check matched sheet Data inside 'Data2'!$A$1, so
        /// Reject could delete a user sheet after a rename.</summary>
        public static bool MarkerRefersToSheet(string refersTo, string sheetName)
        {
            if (string.IsNullOrEmpty(refersTo) ||
                string.IsNullOrEmpty(sheetName)) return false;
            string r = refersTo.Trim();
            if (r.StartsWith("=", StringComparison.Ordinal))
                r = r.Substring(1);
            if (r.IndexOf("#REF", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            string name;
            if (r.StartsWith("'", StringComparison.Ordinal))
            {
                var sb = new StringBuilder();
                int i = 1;
                bool closed = false;
                while (i < r.Length)
                {
                    if (r[i] == '\'')
                    {
                        if (i + 1 < r.Length && r[i + 1] == '\'')
                        { sb.Append('\''); i += 2; continue; }
                        closed = true;
                        break;
                    }
                    sb.Append(r[i]);
                    i++;
                }
                if (!closed) return false;
                name = sb.ToString();
            }
            else
            {
                int bang = r.IndexOf('!');
                if (bang <= 0) return false;
                name = r.Substring(0, bang);
            }
            return string.Equals(name, sheetName,
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>ExcelRange revert guard: every live cell must
        /// still equal the stamped after-cell (the change landed) or
        /// the before-cell (it never landed / was already undone by
        /// hand). Anything else is a later user edit Reject must not
        /// erase. Legacy entries without after-cells keep the old
        /// unconditional restore (returns true).</summary>
        public static bool ExcelRangeGuardAllows(
            List<JournalCellSnapshot> before,
            List<JournalCellSnapshot> after,
            List<JournalCellSnapshot> live)
        {
            if (after == null || after.Count == 0) return true;
            if (before == null || live == null) return false;
            foreach (var afterCell in after)
            {
                if (afterCell == null) return false;
                var liveCell = live.FirstOrDefault(c => c != null &&
                    c.Row == afterCell.Row && c.Col == afterCell.Col);
                if (liveCell == null) return false;
                if (SameCell(liveCell, afterCell)) continue;
                var beforeCell = before.FirstOrDefault(c => c != null &&
                    c.Row == afterCell.Row && c.Col == afterCell.Col);
                if (beforeCell == null || !SameCell(liveCell, beforeCell))
                    return false;
            }
            return true;
        }

        private static bool SameCell(JournalCellSnapshot a,
            JournalCellSnapshot b)
        {
            if (!string.Equals(a.Kind ?? "", b.Kind ?? "",
                    StringComparison.OrdinalIgnoreCase)) return false;
            // Style is part of the after-state: a highlight_range
            // change leaves the value untouched, so a value-only
            // guard let Reject restore the before-style over a later
            // user restyle. Captured style must match exactly
            // (unknown sentinels included).
            if (!string.Equals(a.NumberFormat ?? "", b.NumberFormat ?? "",
                    StringComparison.Ordinal) ||
                !string.Equals(a.FontName ?? "", b.FontName ?? "",
                    StringComparison.OrdinalIgnoreCase) ||
                a.FontSize != b.FontSize || a.Bold != b.Bold ||
                a.Italic != b.Italic ||
                !string.Equals(a.FontColorOle ?? "", b.FontColorOle ?? "",
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.FillColorOle ?? "", b.FillColorOle ?? "",
                    StringComparison.OrdinalIgnoreCase))
                return false;
            string av = a.Value ?? "", bv = b.Value ?? "";
            if (string.Equals(a.Kind, "number",
                    StringComparison.OrdinalIgnoreCase))
            {
                double x, y;
                if (double.TryParse(av,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out x) &&
                    double.TryParse(bv,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out y))
                    return x == y;
            }
            return string.Equals(av, bv, StringComparison.Ordinal);
        }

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
                Cells = Cells, AfterCells = AfterCells,
                Sheets = Sheets, SheetMarkers = SheetMarkers,
                SheetContentHashes = SheetContentHashes,
                WordStart = WordStart,
                BeforeText = BeforeText, AfterText = AfterText,
                SlideIndex = SlideIndex, SlideId = SlideId,
                SlideMoveToIndex = SlideMoveToIndex,
                ShapeName = ShapeName, ShapeId = ShapeId,
                TableRow = TableRow, TableColumn = TableColumn,
                WordSectionIndex = WordSectionIndex, WordStory = WordStory,
                WordAnchorBefore = WordAnchorBefore,
                WordAnchorAfter = WordAnchorAfter,
                WordHeaderLinkToPrevious = WordHeaderLinkToPrevious,
                HasWordParaSpaceBefore = HasWordParaSpaceBefore,
                WordParaSpaceBefore = WordParaSpaceBefore,
                WordHeaderFooterFormatVerified =
                    WordHeaderFooterFormatVerified,
                WordHeaderFooterBeforeFormat =
                    WordHeaderFooterBeforeFormat,
                WordHeaderFooterAfterFormat =
                    WordHeaderFooterAfterFormat,
                WordSectionCount = WordSectionCount,
                WordSectionFingerprint = WordSectionFingerprint,
                WordOccurrences = WordOccurrences,
                WordGuardHash = WordGuardHash, WordGuardLength = WordGuardLength,
                CapabilityId = CapabilityId, ChangedFields = ChangedFields,
                ShapeBefore = ShapeBefore, ShapeAfter = ShapeAfter,
                TableBefore = TableBefore, TableAfter = TableAfter,
                SlideBefore = SlideBefore, SlideAfter = SlideAfter,
                ExistingShapeIds = ExistingShapeIds,
                PptCreatedContentHash = PptCreatedContentHash,
                BookmarkName = BookmarkName, WordEnd = WordEnd,
                HasWordParaState = HasWordParaState,
                WordParaStyle = WordParaStyle,
                WordParaAlignment = WordParaAlignment,
                WordParaReadingOrder = WordParaReadingOrder,
                WordParaSpaceAfter = WordParaSpaceAfter,
                WordParaLineSpacing = WordParaLineSpacing,
                WordParaLineSpacingRule = WordParaLineSpacingRule,
                WordParaFontSize = WordParaFontSize,
                WordParaFontBold = WordParaFontBold,
                WordParaFontName = WordParaFontName,
                WordParaFontSizeBi = WordParaFontSizeBi,
                WordParaFontBoldBi = WordParaFontBoldBi,
                WordParaFontNameBi = WordParaFontNameBi,
                WordParaFontColorOle = WordParaFontColorOle,
                WordAfterParaState = WordAfterParaState,
                Truncated = Truncated
            };
            switch (Kind)
            {
                case JournalRevertKind.ExcelRange:
                    // Without stamped after-cells a partial apply
                    // cannot prove what landed: restoring before-cells
                    // could erase edits the user made after the
                    // failure. Evidence only then.
                    if (AfterCells == null || AfterCells.Count == 0)
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.WordHeaderFooterText:
                    if (AfterText == null ||
                        !WordHeaderFooterFormatVerified ||
                        string.IsNullOrEmpty(
                            WordHeaderFooterBeforeFormat) ||
                        string.IsNullOrEmpty(
                            WordHeaderFooterAfterFormat))
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.WordRangeText:
                case JournalRevertKind.PowerPointNotesText:
                case JournalRevertKind.PowerPointShapeText:
                case JournalRevertKind.ExcelShapeText:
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
                    // Id alone deletes whatever the user later made
                    // of a partially-created slide: the content hash
                    // stamped on the actual partial state is the
                    // guard, so hashless is evidence-only.
                    if (SlideId == 0 ||
                        string.IsNullOrEmpty(PptCreatedContentHash))
                        copy.Truncated = true;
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
                case JournalRevertKind.WordBookmark:
                    // Safe after a partial failure: if the delete
                    // never landed the bookmark still exists and the
                    // revert refuses; if it landed, the guard hash
                    // proves the text is exactly as captured.
                    if (string.IsNullOrEmpty(BookmarkName) ||
                        string.IsNullOrEmpty(WordGuardHash) ||
                        WordEnd < WordStart)
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.PowerPointSlideMove:
                    // Revert verifies the live index is the after (or
                    // untouched before) index before moving, so a
                    // partial failure cannot move a slide the user
                    // has since repositioned.
                    if (SlideId == 0 || SlideIndex < 1 ||
                        SlideMoveToIndex < 1)
                        copy.Truncated = true;
                    break;
                case JournalRevertKind.PowerPointCreatedShape:
                    // Same rule as a new slide: only the shape id stamped
                    // from the object this apply actually created is safe
                    // to delete after a partial failure.
                    if (ShapeId == 0 || SlideId == 0 ||
                        string.IsNullOrEmpty(PptCreatedContentHash))
                        copy.Truncated = true;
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
        /// <summary>True only when this entry actually reached the
        /// persistent journal file. Session-only: a loaded entry is
        /// persisted by definition, so this never serializes.</summary>
        [JsonIgnore]
        public bool Persisted;

        private static string HashName(string name)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(
                    name.Trim().ToLowerInvariant()));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>Stable document identity key for the PERSISTENT
        /// journal: hash of the full path, case-insensitive like
        /// Windows paths. Null for no document — and for an unsaved
        /// document, whose FullName is the bare name (Document1):
        /// keying on it let a later, different Document1 match the
        /// entry and revert into a document OMNIX never touched.
        /// Unsaved entries stay as evidence, never revertible.</summary>
        public static string DocumentKeyFor(string documentFullName)
        {
            if (string.IsNullOrWhiteSpace(documentFullName)) return null;
            string name = documentFullName.Trim();
            if (name.IndexOf('\\') < 0 && name.IndexOf('/') < 0)
                return null; // bare name = unsaved document
            return HashName(name);
        }

        /// <summary>Preview-to-apply session pin: bare unsaved names
        /// are unique inside one Office session (Document1/Document2),
        /// so the pin may hash them; only the persistent journal
        /// must not.</summary>
        public static string SessionPinKeyFor(string documentFullName)
        {
            if (string.IsNullOrWhiteSpace(documentFullName)) return null;
            return HashName(documentFullName);
        }

        /// <summary>True when a revert may run in the document named by
        /// <paramref name="activeDocumentFullName"/>: keyed entries
        /// must match exactly, and a legacy entry without a key
        /// matches NOTHING — it used to match every document, so
        /// Reject in the wrong workbook/document/presentation
        /// restored before-values into a file OMNIX never touched.
        /// The entry stays as evidence; it is simply not revertible.</summary>
        public bool MatchesDocument(string activeDocumentFullName)
        {
            if (string.IsNullOrEmpty(DocumentKey)) return false;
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
                if (string.IsNullOrEmpty(DocumentKey)) return false;
                if (Snapshot == null || Snapshot.Truncated) return false;
                // Payload completeness: a snapshot missing the data its
                // revert needs (legacy/corrupt/hand-edited journal) must
                // not offer Reject — adapters would either no-op and
                // report success (empty ExcelRange cells) or write
                // without a guard (Word/PowerPoint text with no
                // AfterText to verify against).
                var s = Snapshot;
                switch (s.Kind)
                {
                    case JournalRevertKind.ExcelRange:
                        // Unstamped after-cells (stamp failed after a
                        // successful apply, or a legacy entry) leave
                        // Reject with no after-guard: restoring
                        // before-cells would erase later user edits.
                        return !string.IsNullOrEmpty(s.Sheet) &&
                               s.Cells != null && s.Cells.Count > 0 &&
                               s.Cells.All(c => c != null) &&
                               s.AfterCells != null &&
                               s.AfterCells.Count > 0 &&
                               s.AfterCells.All(c => c != null);
                    case JournalRevertKind.ExcelNewSheets:
                        // Name-only identity deletes a user's own
                        // sheet recreated under a created name; only
                        // the stamped identity markers (parallel to
                        // Sheets) prove these are OMNIX's sheets.
                        // Legacy/mismatched entries are evidence-only.
                        return s.Sheets != null && s.Sheets.Count > 0 &&
                               s.Sheets.All(n => !string.IsNullOrEmpty(n)) &&
                               s.SheetMarkers != null &&
                               s.SheetMarkers.Count == s.Sheets.Count &&
                               s.SheetMarkers.All(
                                   m => !string.IsNullOrEmpty(m)) &&
                               // Content hashes (parallel): identity
                               // alone deleted user rows entered on
                               // the created sheet after the build.
                               s.SheetContentHashes != null &&
                               s.SheetContentHashes.Count ==
                                   s.Sheets.Count &&
                               s.SheetContentHashes.All(
                                   h => !string.IsNullOrEmpty(h));
                    case JournalRevertKind.WordRangeText:
                        return s.BeforeText != null && s.AfterText != null;
                    case JournalRevertKind.WordHeaderFooterText:
                        // Unverified (pre-fix) entries may hide a
                        // mixed-format original plain text cannot
                        // restore; evidence-only like hashless
                        // legacy entries.
                        return s.BeforeText != null &&
                               s.AfterText != null &&
                               s.WordHeaderFooterFormatVerified &&
                               !string.IsNullOrEmpty(
                                   s.WordHeaderFooterBeforeFormat) &&
                               !string.IsNullOrEmpty(
                                   s.WordHeaderFooterAfterFormat);
                    case JournalRevertKind.PowerPointNotesText:
                        // Index fallback reverts the wrong slide after
                        // an insert/delete; only the stamped stable id
                        // proves identity (same rule as new-slide).
                        return s.BeforeText != null && s.AfterText != null &&
                               s.SlideId != 0;
                    case JournalRevertKind.PowerPointShapeText:
                        return s.BeforeText != null && s.AfterText != null &&
                               s.SlideId != 0 && s.ShapeId != 0;
                    case JournalRevertKind.ExcelShapeText:
                        // Name-only identity could restore text into a
                        // recreated shape; the stable id proves it.
                        return s.BeforeText != null && s.AfterText != null &&
                               !string.IsNullOrEmpty(s.Sheet) &&
                               !string.IsNullOrEmpty(s.ShapeName) &&
                               s.ShapeId != 0;
                    case JournalRevertKind.WordFindReplace:
                        return s.BeforeText != null && s.AfterText != null &&
                               s.WordOccurrences != null &&
                               s.WordOccurrences.Count > 0 &&
                               !string.IsNullOrEmpty(s.WordGuardHash);
                    case JournalRevertKind.PowerPointNewSlide:
                        // Index/title fallback can match a slide OMNIX
                        // did not create; only the stamped stable id
                        // proves identity, and only the content hash
                        // proves it still holds what OMNIX created
                        // (hashless legacy/partial entries deleted
                        // the user's later edits unguarded).
                        return s.SlideId != 0 &&
                               !string.IsNullOrEmpty(
                                   s.PptCreatedContentHash);
                    case JournalRevertKind.PowerPointShapeState:
                        return s.ShapeBefore != null && s.ShapeAfter != null &&
                               s.ChangedFields != null &&
                               s.ChangedFields.Count > 0 &&
                               s.SlideId != 0 && s.ShapeId != 0;
                    case JournalRevertKind.PowerPointTableState:
                        return s.TableBefore != null && s.TableAfter != null &&
                               s.SlideId != 0 && s.ShapeId != 0;
                    case JournalRevertKind.PowerPointSlideState:
                        return s.SlideBefore != null && s.SlideAfter != null &&
                               s.ChangedFields != null &&
                               s.ChangedFields.Count > 0 &&
                               s.SlideId != 0;
                    case JournalRevertKind.PowerPointSlideMove:
                        return s.SlideId != 0 && s.SlideIndex >= 1 &&
                               s.SlideMoveToIndex >= 1;
                    case JournalRevertKind.PowerPointCreatedShape:
                        // Shape ids are slide-local: without the stable
                        // slide id an index fallback can delete a shape
                        // on the wrong slide after an insert.
                        return s.ShapeId != 0 && s.SlideId != 0 &&
                               !string.IsNullOrEmpty(
                                   s.PptCreatedContentHash);
                    case JournalRevertKind.WordBookmark:
                        return !string.IsNullOrEmpty(s.BookmarkName) &&
                               !string.IsNullOrEmpty(s.WordGuardHash) &&
                               s.WordEnd >= s.WordStart;
                    default:
                        return false;
                }
            }
        }

        /// <summary>Adapter-side revert gate (defense in depth: the
        /// bubble disables Reject, but TryRevertChange fallbacks —
        /// slide by index, shape by name, title match — must never
        /// run for a decided, host-mismatched or keyless entry).</summary>
        public bool CanRevert(string host)
        {
            return Reversible &&
                   (State == JournalState.PendingReview ||
                    State == JournalState.RevertFailed) &&
                   string.Equals(Host, host,
                       StringComparison.OrdinalIgnoreCase);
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
            try { root = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}"); }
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
                // Args wrapper required (engine contract): flattened
                // root args are not executed, so labelling slide 3
                // while apply defaults to slide 1 misled approval.
                args = root["args"] as JObject ?? new JObject();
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
            // Same digit-aware parse apply/snapshot use: slide "۲"
            // or "2.0" lost its citation and the approval chip
            // named no target.
            if (!string.IsNullOrEmpty(slide) &&
                HostGuards.TryParseIntArg(slide, out slideNumber) &&
                slideNumber > 0)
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
                HostGuards.TryParseIntArg(paragraph,
                    out paragraphNumber) && paragraphNumber > 0)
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
                case "document.template_cv":
                    return "Document end (CV template)";
                case "document.template_inquiry":
                    return "Document end (inquiry template)";
                case "document.template_proposal":
                    return "Document end (proposal template)";
                case "document.template_certificate":
                    return "Document end (certificate template)";
                case "document.template_contract":
                    return "Document end (contract template)";
                case "document.template_petition":
                    return "Document end (petition template)";
                case "document.template_introduction":
                    return "Document end (introduction template)";
                case "document.template_leave":
                    return "Document end (leave request template)";
                case "document.template_invitation":
                    return "Document end (invitation template)";
                case "document.template_notice":
                    return "Document end (notice template)";
                case "document.template_resignation":
                    return "Document end (resignation template)";
                case "document.template_job_application":
                    return "Document end (job application template)";
                case "document.template_commitment":
                    return "Document end (commitment template)";
                case "document.template_receipt":
                    return "Document end (receipt template)";
                case "document.template_guarantee":
                    return "Document end (guarantee template)";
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
        public const int MaxSnapshotCellChars = 1000000;
        private const long MaxFileBytes = 4L * 1024 * 1024;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OMNIXJ01");
        private static readonly object Gate = new object();
        private static ChangeJournalStore _default;

        private readonly string _path;
        // Set when the on-disk file exists but cannot be read as
        // a journal (corrupt/oversize/DPAPI/plaintext-on-Windows):
        // the next save quarantines it instead of silently
        // replacing the whole history with one entry.
        private bool _quarantinePending;

        public ChangeJournalStore(string path) { _path = path; }

        // Excel/Word/PowerPoint share one journal file but not
        // this process Gate: whole-file read-modify-write without
        // a cross-process mutex lost the other host's entry (or
        // resurrected a rejected one) while both reported true.
        internal static string MutexNameFor(string path)
        {
            string normalized = path ?? "";
            try
            {
                if (normalized.StartsWith("\\\\?\\",
                        StringComparison.Ordinal))
                    normalized = normalized.Substring(4);
                if (normalized.Length > 0)
                    normalized = Path.GetFullPath(normalized);
            }
            catch { }
            uint hash = 2166136261u;
            foreach (char ch in normalized.ToLowerInvariant())
            { hash ^= ch; hash *= 16777619u; }
            return "Local\\OMNIX-Journal-" +
                hash.ToString("x8",
                    System.Globalization.CultureInfo.InvariantCulture);
        }

        // Null = timeout/unavailable: caller must NOT save
        // unlocked. Abandoned = previous holder died; the load
        // below quarantines a torn file if it left one.
        private Mutex AcquireCrossProcessMutex()
        {
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(false, MutexNameFor(_path));
                bool acquired;
                try { acquired = mutex.WaitOne(5000); }
                catch (AbandonedMutexException) { acquired = true; }
                if (acquired) return mutex;
            }
            catch { }
            if (mutex != null) try { mutex.Dispose(); } catch { }
            return null;
        }

        private static void ReleaseCrossProcessMutex(Mutex mutex)
        {
            if (mutex == null) return;
            try { mutex.ReleaseMutex(); } catch { }
            try { mutex.Dispose(); } catch { }
        }

        public static ChangeJournalStore Default
        {
            get
            {
                lock (Gate)
                {
                    if (_default == null)
                    {
                        string dir = Path.Combine(
                            OMNIX.Core.Logging.OmnixDataPaths.LocalOmnixDir, "journal");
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
            entry.Id = Cap(entry.Id, 128);
            entry.Host = Cap(entry.Host, 40);
            entry.ToolName = Cap(entry.ToolName, 100);
            entry.CapabilityId = Cap(entry.CapabilityId, 100);
            if (entry.Citations != null)
            {
                if (entry.Citations.Count > 60)
                    entry.Citations = entry.Citations.Take(60).ToList();
                foreach (var citation in entry.Citations)
                    if (citation != null)
                    {
                        citation.Sheet = Cap(citation.Sheet, 100);
                        citation.Address = Cap(citation.Address, 100);
                        citation.Label = Cap(citation.Label, 400);
                        citation.Explanation = Cap(citation.Explanation, 2000);
                    }
            }
            var snapshot = entry.Snapshot;
            if (snapshot != null)
            {
                // AfterCells capped exactly like Cells: uncapped, one
                // entry evicted the whole journal and then made the
                // file unloadable (>16 MB load cap).
                foreach (var cellList in new[]
                         { snapshot.Cells, snapshot.AfterCells })
                {
                    if (cellList == null) continue;
                    if (cellList.Count > MaxSnapshotCells)
                        snapshot.Truncated = true;
                    foreach (var cell in cellList.Take(MaxSnapshotCells))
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
                if (snapshot.Cells != null &&
                    snapshot.Cells.Count > MaxSnapshotCells)
                    snapshot.Cells = snapshot.Cells.Take(MaxSnapshotCells).ToList();
                if (snapshot.AfterCells != null &&
                    snapshot.AfterCells.Count > MaxSnapshotCells)
                    snapshot.AfterCells = snapshot.AfterCells
                        .Take(MaxSnapshotCells).ToList();
                // Per-list caps still allowed 2000x4000 chars in
                // EACH list: one entry wrote a >16MB journal file
                // that LoadLocked then refused forever (every later
                // append/load failed, history unreachable). Bound
                // the entry's total cell text; over-budget is
                // evidence-only (Truncated) with cells dropped.
                long totalCellChars = 0;
                foreach (var cellList in new[]
                         { snapshot.Cells, snapshot.AfterCells })
                    if (cellList != null)
                        foreach (var cell in cellList)
                            if (cell != null && cell.Value != null)
                                totalCellChars += cell.Value.Length;
                if (totalCellChars > MaxSnapshotCellChars)
                {
                    snapshot.Truncated = true;
                    snapshot.Cells = null;
                    snapshot.AfterCells = null;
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
                if (snapshot.BookmarkName != null &&
                    snapshot.BookmarkName.Length > 40)
                    snapshot.Truncated = true;
                snapshot.BookmarkName = Cap(snapshot.BookmarkName, 40);
                if ((snapshot.WordAnchorBefore != null &&
                     snapshot.WordAnchorBefore.Length > WordReview.AnchorChars) ||
                    (snapshot.WordAnchorAfter != null &&
                     snapshot.WordAnchorAfter.Length > WordReview.AnchorChars))
                    snapshot.Truncated = true;
                snapshot.WordAnchorBefore = Cap(snapshot.WordAnchorBefore,
                    WordReview.AnchorChars);
                snapshot.WordAnchorAfter = Cap(snapshot.WordAnchorAfter,
                    WordReview.AnchorChars);
                snapshot.WordGuardHash = Cap(snapshot.WordGuardHash, 128);
                snapshot.PptCreatedContentHash =
                    Cap(snapshot.PptCreatedContentHash, 128);
                // PowerPoint state snapshots: an over-cap table (cells or
                // total text) is evidence only, never a partial restore.
                foreach (var table in new[] { snapshot.TableBefore, snapshot.TableAfter })
                {
                    if (table == null) continue;
                    // Caps flagged Truncated but never trimmed:
                    // one huge table evicted every other entry
                    // in SaveLocked and could write far past
                    // MaxFileBytes (next load then wiped it).
                    if (table.RowHeights != null &&
                        table.RowHeights.Count > 400)
                    {
                        snapshot.Truncated = true;
                        table.RowHeights =
                            table.RowHeights.Take(400).ToList();
                    }
                    if (table.ColumnWidths != null &&
                        table.ColumnWidths.Count > 400)
                    {
                        snapshot.Truncated = true;
                        table.ColumnWidths =
                            table.ColumnWidths.Take(400).ToList();
                    }
                    if (table.CellTexts == null) continue;
                    if (table.CellTexts.Count > 400 ||
                        table.CellTexts.Sum(t => t == null ? 0 : t.Length) > 20000)
                    {
                        snapshot.Truncated = true;
                        var keptTexts = new List<string>();
                        int keptChars = 0;
                        foreach (string text in table.CellTexts)
                        {
                            if (keptTexts.Count >= 400) break;
                            string capped = Cap(text, 20000);
                            if (keptChars + (capped == null
                                    ? 0 : capped.Length) > 20000)
                                break;
                            keptTexts.Add(capped);
                            keptChars += capped == null
                                ? 0 : capped.Length;
                        }
                        table.CellTexts = keptTexts;
                    }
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
                {
                    snapshot.Truncated = true;
                    snapshot.ChangedFields =
                        snapshot.ChangedFields.Take(32).ToList();
                }
                // Every other snapshot string is capped too: alt text,
                // hyperlinks, footer/chart text, font names and number
                // formats escaped the caps, so one huge string could
                // bloat the journal file until SaveLocked dropped other
                // entries — and a capped value must never be restored
                // as if it were the original, so over-cap disables
                // Reject exactly like an over-cap cell value.
                Func<string, int, string> capSnapshot = (text, max) =>
                {
                    if (text != null && text.Length > max)
                        snapshot.Truncated = true;
                    return Cap(text, max);
                };
                snapshot.Sheet = capSnapshot(snapshot.Sheet, 100);
                snapshot.Address = capSnapshot(snapshot.Address, 100);
                snapshot.ShapeName = capSnapshot(snapshot.ShapeName, 400);
                snapshot.CapabilityId = capSnapshot(snapshot.CapabilityId, 100);
                if (snapshot.Sheets != null)
                    snapshot.Sheets = snapshot.Sheets
                        .Select(n => capSnapshot(n, 100)).ToList();
                if (snapshot.ChangedFields != null)
                    snapshot.ChangedFields = snapshot.ChangedFields
                        .Select(n => capSnapshot(n, 100)).ToList();
                if (snapshot.SheetMarkers != null)
                {
                    if (snapshot.SheetMarkers.Count > 40)
                    {
                        snapshot.Truncated = true;
                        snapshot.SheetMarkers =
                            snapshot.SheetMarkers.Take(40).ToList();
                    }
                    snapshot.SheetMarkers = snapshot.SheetMarkers
                        .Select(n => capSnapshot(n, 200)).ToList();
                }
                if (snapshot.SheetContentHashes != null)
                {
                    if (snapshot.SheetContentHashes.Count > 40)
                    {
                        snapshot.Truncated = true;
                        snapshot.SheetContentHashes =
                            snapshot.SheetContentHashes.Take(40).ToList();
                    }
                    snapshot.SheetContentHashes =
                        snapshot.SheetContentHashes
                            .Select(n => capSnapshot(n, 200)).ToList();
                }
                snapshot.WordParaStyle =
                    capSnapshot(snapshot.WordParaStyle, 400);
                snapshot.WordParaFontName =
                    capSnapshot(snapshot.WordParaFontName, 400);
                snapshot.WordParaFontNameBi =
                    capSnapshot(snapshot.WordParaFontNameBi, 400);
                snapshot.WordAfterParaState =
                    capSnapshot(snapshot.WordAfterParaState, 1000);
                snapshot.WordSectionFingerprint =
                    capSnapshot(snapshot.WordSectionFingerprint, 400);
                snapshot.WordHeaderFooterBeforeFormat =
                    capSnapshot(
                        snapshot.WordHeaderFooterBeforeFormat, 2000);
                snapshot.WordHeaderFooterAfterFormat =
                    capSnapshot(
                        snapshot.WordHeaderFooterAfterFormat, 2000);
                foreach (var cellList in new[]
                         { snapshot.Cells, snapshot.AfterCells })
                    if (cellList != null)
                    foreach (var cell in cellList)
                        if (cell != null)
                        {
                            cell.Kind = capSnapshot(cell.Kind, 20);
                            cell.NumberFormat =
                                capSnapshot(cell.NumberFormat, 400);
                            cell.FontName = capSnapshot(cell.FontName, 400);
                            cell.FontColorOle =
                                capSnapshot(cell.FontColorOle, 50);
                            cell.FillColorOle =
                                capSnapshot(cell.FillColorOle, 50);
                        }
                foreach (var shape in new[]
                             { snapshot.ShapeBefore, snapshot.ShapeAfter })
                {
                    if (shape == null) continue;
                    shape.Name = capSnapshot(shape.Name, 400);
                    shape.FillColorOle = capSnapshot(shape.FillColorOle, 50);
                    shape.LineColorOle = capSnapshot(shape.LineColorOle, 50);
                    shape.FontColorOle = capSnapshot(shape.FontColorOle, 50);
                    shape.FontName = capSnapshot(shape.FontName, 400);
                    shape.FontNameComplexScript =
                        capSnapshot(shape.FontNameComplexScript, 400);
                    shape.HyperlinkAddress =
                        capSnapshot(shape.HyperlinkAddress, 4000);
                    shape.AlternativeText =
                        capSnapshot(shape.AlternativeText, 4000);
                    shape.ChartTitle = capSnapshot(shape.ChartTitle, 4000);
                    shape.RichTextFormat =
                        capSnapshot(shape.RichTextFormat, 4000);
                }
                foreach (var slide in new[]
                             { snapshot.SlideBefore, snapshot.SlideAfter })
                {
                    if (slide == null) continue;
                    slide.LayoutName = capSnapshot(slide.LayoutName, 400);
                    slide.DesignName = capSnapshot(slide.DesignName, 400);
                    slide.BackgroundColorOle =
                        capSnapshot(slide.BackgroundColorOle, 50);
                    slide.FooterText = capSnapshot(slide.FooterText, 4000);
                }
                foreach (var table in new[]
                             { snapshot.TableBefore, snapshot.TableAfter })
                {
                    if (table == null || table.CellTexts == null) continue;
                    // Trim, not just flag: an untrimmed 75x75 table
                    // persisted ~22M chars and evicted the journal.
                    table.CellTexts = table.CellTexts.Take(400)
                        .Select(t => capSnapshot(t, 4000)).ToList();
                    int cellChars = 0;
                    table.CellTexts = table.CellTexts.TakeWhile(t =>
                    {
                        cellChars += t == null ? 0 : t.Length;
                        return cellChars <= 20000;
                    }).ToList();
                    if (table.RowHeights != null &&
                        table.RowHeights.Count > 400)
                        table.RowHeights =
                            table.RowHeights.Take(400).ToList();
                    if (table.ColumnWidths != null &&
                        table.ColumnWidths.Count > 400)
                        table.ColumnWidths =
                            table.ColumnWidths.Take(400).ToList();
                }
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
                Mutex mutex = AcquireCrossProcessMutex();
                if (mutex == null) return false;
                try
                {
                    var entries = LoadLocked();
                    // Full of undecided entries: refuse visibly
                    // (return false) instead of silently evicting
                    // the oldest pending/RevertFailed entry, whose
                    // Reject the user never got to decide.
                    if (entry.State != JournalState.Accepted &&
                        entry.State != JournalState.Rejected &&
                        entries.Count(e => e != null &&
                            e.State != JournalState.Accepted &&
                            e.State != JournalState.Rejected) >= MaxEntries)
                        return false;
                    Prepare(entry);
                    // Retried append (ambiguous false) duplicated
                    // the id; UpdateState then updated only the
                    // first copy and Reject was offered twice.
                    int existing = entries.FindIndex(
                        e => e.Id == entry.Id);
                    if (existing >= 0) entries[existing] = entry;
                    else entries.Add(entry);
                    var kept = ApplyCaps(entries, DateTime.UtcNow);
                    SaveLocked(kept);
                    // A capped-out entry (future/aged/evicted)
                    // was reported persisted when it was not.
                    return kept.Any(e => e.Id == entry.Id);
                }
                catch { return false; }
                finally { ReleaseCrossProcessMutex(mutex); }
            }
        }

        /// <summary>Persist a review-state change for an existing entry.</summary>
        public bool UpdateState(JournalEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id)) return false;
            lock (Gate)
            {
                Mutex mutex = AcquireCrossProcessMutex();
                if (mutex == null) return false;
                try
                {
                    var entries = LoadLocked();
                    int index = entries.FindIndex(e => e.Id == entry.Id);
                    // Same undecided cap as Append: UpdateState
                    // adding a missing pending entry (append had
                    // failed / session-only) silently persisted
                    // entry 201+ past MaxEntries.
                    bool undecided = entry.State != JournalState.Accepted &&
                        entry.State != JournalState.Rejected;
                    bool increasesUndecided = undecided &&
                        (index < 0 || entries[index].State ==
                            JournalState.Accepted ||
                         entries[index].State == JournalState.Rejected);
                    if (increasesUndecided &&
                        entries.Count(e => e != null &&
                            e.State != JournalState.Accepted &&
                            e.State != JournalState.Rejected) >= MaxEntries)
                        return false;
                    if (index < 0) entries.Add(Prepare(entry));
                    else entries[index] = Prepare(entry);
                    var kept = ApplyCaps(entries, DateTime.UtcNow);
                    SaveLocked(kept);
                    return kept.Any(e => e.Id == entry.Id);
                }
                catch { return false; }
                finally { ReleaseCrossProcessMutex(mutex); }
            }
        }

        public List<JournalEntry> Load()
        {
            lock (Gate)
            {
                // Consistent snapshot: reading mid-Replace in
                // another host could quarantine a healthy file.
                Mutex mutex = AcquireCrossProcessMutex();
                if (mutex == null) return new List<JournalEntry>();
                try { return ApplyCaps(LoadLocked(), DateTime.UtcNow); }
                catch { return new List<JournalEntry>(); }
                finally { ReleaseCrossProcessMutex(mutex); }
            }
        }

        /// <summary>Undecided entries for exactly this host+document,
        /// oldest first: what a restarted pane re-offers for review.
        /// The journal was write-only (Load had no caller), so a
        /// pending Reject vanished from the UI on restart while the
        /// entry sat on disk. Keyless/unsaved documents match
        /// nothing (MatchesDocument), decided entries stay decided.</summary>
        public static List<JournalEntry> PendingForDocument(
            IList<JournalEntry> entries, string host,
            string documentFullName)
        {
            var pending = new List<JournalEntry>();
            if (entries == null) return pending;
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                if (entry.State != JournalState.PendingReview &&
                    entry.State != JournalState.RevertFailed) continue;
                if (!string.Equals(entry.Host, host,
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (!entry.MatchesDocument(documentFullName)) continue;
                pending.Add(entry);
            }
            return pending.OrderBy(e => e.TimestampUtc).ToList();
        }

        /// <summary>Age + count caps. Only DECIDED (accepted/rejected)
        /// entries are ever evicted: pending/RevertFailed entries are
        /// the user's unmade review decisions, and silently dropping
        /// one (age or count cap) destroyed its Reject without a
        /// word. Undecided overflow is kept here and refused at
        /// Append instead, where the failure is visible. Future-dated
        /// entries (clock moved back, tampered file) still drop:
        /// they would otherwise never age out; a day of skew allowed.</summary>
        public static List<JournalEntry> ApplyCaps(List<JournalEntry> entries, DateTime nowUtc)
        {
            if (entries == null) return new List<JournalEntry>();
            var kept = entries
                .Where(e => e != null &&
                            (e.TimestampUtc - nowUtc).TotalDays <= 1 &&
                            ((nowUtc - e.TimestampUtc).TotalDays <= MaxAgeDays ||
                             (e.State != JournalState.Accepted &&
                              e.State != JournalState.Rejected)))
                .OrderBy(e => e.TimestampUtc)
                .ToList();
            while (kept.Count > MaxEntries)
            {
                int decided = kept.FindIndex(e =>
                    e.State == JournalState.Accepted || e.State == JournalState.Rejected);
                if (decided < 0) break;
                kept.RemoveAt(decided);
            }
            return kept;
        }

        // Missing file = empty journal. A file that EXISTS but cannot
        // be read back (oversize, DPAPI failure, plaintext on Windows,
        // null/corrupt payload) THROWS: callers must fail closed and
        // leave the file untouched. Returning empty here made the
        // next Append overwrite the whole history with one entry.
        private List<JournalEntry> LoadLocked()
        {
            if (!File.Exists(_path))
            { _quarantinePending = false; return new List<JournalEntry>(); }
            // Bounded read: a corrupt/foreign huge file must not OOM the
            // add-in on every append. Saves cap at MaxFileBytes, so
            // anything far beyond that is not a journal we wrote.
            if (new FileInfo(_path).Length > MaxFileBytes * 4)
            {
                _quarantinePending = true;
                throw new InvalidDataException(
                    "Journal file is oversize; refusing to overwrite it.");
            }
            byte[] raw = File.ReadAllBytes(_path);
            if (raw.Length == 0)
            { _quarantinePending = false; return new List<JournalEntry>(); }
            string json;
            if (StartsWith(raw, Magic))
            {
                byte[] plain = Dpapi.Unprotect(raw.Skip(Magic.Length).ToArray());
                if (plain == null)
                {
                    _quarantinePending = true;
                    throw new InvalidDataException(
                        "Journal cannot be decrypted; refusing to overwrite it.");
                }
                json = Encoding.UTF8.GetString(plain);
            }
            else if (Dpapi.IsWindows)
                // Save refuses plaintext on Windows; Load must too, or a
                // planted plaintext journal (fake entries offering to
                // delete sheets/slides on Reject) bypasses DPAPI entirely.
            {
                _quarantinePending = true;
                throw new InvalidDataException(
                    "Journal is plaintext on Windows; refusing to use or overwrite it.");
            }
            else json = Encoding.UTF8.GetString(raw);
            List<JournalEntry> entries;
            try
            {
                entries = JsonConvert.DeserializeObject<
                    List<JournalEntry>>(json);
            }
            catch
            {
                _quarantinePending = true;
                return new List<JournalEntry>();
            }
            // A later healthy file (another host repaired it)
            // must not be quarantined by a stale flag.
            _quarantinePending = false;
            if (entries == null)
                throw new InvalidDataException(
                    "Journal payload is empty; refusing to overwrite it.");
            return entries;
        }

        private void SaveLocked(List<JournalEntry> entries)
        {
            // Whole-file cap: shrink by dropping oldest DECIDED only.
            // If undecided entries alone exceed the cap, refuse the
            // save (original file preserved) instead of silently
            // evicting pending/RevertFailed review decisions.
            string json = JsonConvert.SerializeObject(entries);
            while (Encoding.UTF8.GetByteCount(json) > MaxFileBytes && entries.Count > 1)
            {
                int decided = entries.FindIndex(e =>
                    e.State == JournalState.Accepted || e.State == JournalState.Rejected);
                if (decided < 0)
                    throw new IOException(
                        "Journal is full of undecided entries; review them before more changes can be journalled.");
                entries.RemoveAt(decided);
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
            if (_quarantinePending && File.Exists(_path))
            {
                // Preserve the unreadable history for diagnosis
                // instead of destroying it with this save.
                // If the move fails, abort: clearing the flag
                // and Replace-ing destroyed the corrupt history
                // the quarantine exists to preserve.
                File.Move(_path, _path + ".corrupt-" +
                    DateTime.UtcNow.ToString(
                        "yyyyMMddHHmmss") + "-" +
                    Guid.NewGuid().ToString("N")
                        .Substring(0, 8));
                _quarantinePending = false;
            }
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
