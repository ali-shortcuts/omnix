using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Pure (no-COM) decisions behind PowerPoint slide-master fidelity and
    /// shape/table snapshot revert, so they are unit-tested on any OS and
    /// the COM adapter only captures/applies what this file decides.
    ///
    /// Master fidelity rule: a deck with a real (non-default) theme/master
    /// owns its fonts, colours, sizes and decoration. OMNIX must not paint
    /// over placeholders, text boxes or tables in such a deck, and new
    /// slides must be created from the neighbouring slide's master layout
    /// (Slides.AddSlide) instead of a built-in PpSlideLayout, which lands
    /// on the presentation's first design in a multi-master deck. The
    /// OMNIX design system still styles the plain default Office theme,
    /// where there is no master design to preserve. Persian alignment is
    /// the one exception: script direction is content, not decoration.
    /// </summary>
    public static class PowerPointFidelity
    {
        // ---- master / theme identity ------------------------------------

        /// <summary>True for the plain built-in Office theme (or an unknown
        /// name we could not read as a theme at all is NOT default: when in
        /// doubt, preserve). Only exact known default names qualify.</summary>
        public static bool IsDefaultThemeName(string designName)
        {
            if (string.IsNullOrWhiteSpace(designName)) return false;
            string name = designName.Trim();
            return string.Equals(name, "Office Theme", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Office", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Default Design", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Blank", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether OMNIX direct formatting (font name/size/bold/
        /// colour, accent bar, painted table cells) may be applied.
        /// Placeholders always inherit from the master/layout, so they are
        /// only restyled on the default theme; a brand-new text box/table
        /// has no placeholder inheritance but still sits in the theme, so
        /// the same rule keeps a themed deck coherent.</summary>
        public static bool ApplyDesignSystem(string designName)
        {
            return IsDefaultThemeName(designName);
        }

        /// <summary>Alignment is applied even on a preserved master when
        /// the text script needs it (Persian right-aligned); English text
        /// keeps whatever alignment the master defines.</summary>
        public static bool ApplyScriptAlignment(string designName, bool persianText)
        {
            return persianText || ApplyDesignSystem(designName);
        }

        /// <summary>Shape argument as a one-based index, tolerating
        /// Persian/Arabic-Indic digits ("۲" is shape 2, not a shape
        /// named ۲ — int.TryParse sent it to name lookup and the
        /// write failed or hit a same-named shape). Only a pure
        /// integer spelling qualifies, so a shape named "2.0" or
        /// "1,000" still resolves by name.</summary>
        public static bool TryShapeIndex(string raw, out int index)
        {
            index = 0;
            string entry = HostGuards.NormalizeNumericText(
                (raw ?? "").Trim());
            if (entry.Length == 0) return false;
            int start = entry[0] == '+' || entry[0] == '-' ? 1 : 0;
            if (start == entry.Length) return false;
            for (int i = start; i < entry.Length; i++)
                if (entry[i] < '0' || entry[i] > '9') return false;
            return int.TryParse(entry,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out index);
        }

        /// <summary>Truncate for display without splitting an astral
        /// character: a raw Substring at the cap emitted a lone high
        /// surrogate into previews/maps (broken JSON/UI text).</summary>
        public static string TruncateSafe(string value, int maxChars)
        {
            string text = value ?? "";
            if (maxChars <= 0) return "";
            if (text.Length <= maxChars) return text;
            int cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut);
        }

        /// <summary>Make a master/layout/design name safe for the
        /// semicolon-delimited document map the model reads.</summary>
        public static string MapSafe(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string clean = value.Replace(';', ',').Replace('\r', ' ')
                .Replace('\n', ' ').Trim();
            if (maxChars > 0 && clean.Length > maxChars)
            {
                clean = clean.Substring(0, maxChars);
                // Never split a surrogate pair at the cut: a lone high
                // surrogate renders as a replacement glyph in the map.
                if (clean.Length > 0 &&
                    char.IsHighSurrogate(clean[clean.Length - 1]))
                    clean = clean.Substring(0, clean.Length - 1);
            }
            return clean;
        }

        /// <summary>Text equality the way PowerPoint round-trips it:
        /// paragraph breaks come back as \r whatever line ending was
        /// written, so an exact ordinal guard/read-back against the
        /// argument text (usually \n from the model) always failed for
        /// multi-line notes/shape text — the write landed, then
        /// verification or journal Reject claimed it had changed.</summary>
        public static bool SameText(string a, string b)
        {
            return string.Equals(Normalize(a), Normalize(b),
                StringComparison.Ordinal);
        }

        private static string Normalize(string text)
        {
            return (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
        }

        // ---- custom-layout choice ----------------------------------------

        /// <summary>One custom layout of a slide master, as read from COM:
        /// placeholder kinds present, so a title+body slide never lands on
        /// a chart/picture layout just because it is first in the list.</summary>
        public sealed class LayoutCandidate
        {
            public int Index;               // 1-based in Master.CustomLayouts
            public string Name;
            public bool HasTitle;
            public bool HasBody;
            public bool HasNonTextPlaceholder; // chart/table/picture/media...
            public int PlaceholderCount;
        }

        /// <summary>Pick the layout index for a new slide, or 0 when no
        /// candidate can hold the requested text (caller falls back to a
        /// built-in layout and fails honestly if placeholders are absent).
        /// Exact placeholder match wins; extra placeholders and non-text
        /// placeholders are penalised; ties keep master order.</summary>
        public static int ChooseLayout(IList<LayoutCandidate> candidates,
                                       bool needTitle, bool needBody)
        {
            if (candidates == null) return 0;
            int bestIndex = 0;
            int bestScore = int.MinValue;
            foreach (var candidate in candidates)
            {
                if (candidate == null || candidate.Index < 1) continue;
                if (needTitle && !candidate.HasTitle) continue;
                if (needBody && !candidate.HasBody) continue;
                int score = 0;
                if (candidate.HasTitle == needTitle) score += 40;
                else score -= 25; // title placeholder we will leave empty
                if (candidate.HasBody == needBody) score += 40;
                else score -= 25;
                if (candidate.HasNonTextPlaceholder) score -= 60;
                int wanted = (needTitle ? 1 : 0) + (needBody ? 1 : 0);
                int extra = Math.Max(0, candidate.PlaceholderCount - wanted);
                score -= extra * 5;
                string name = (candidate.Name ?? "").ToLowerInvariant();
                if (needTitle && needBody &&
                    (name.Contains("title and content") ||
                     name.Contains("title and text"))) score += 10;
                if (needTitle && !needBody &&
                    (name.Contains("title only") || name.Contains("title slide")))
                    score += 10;
                if (!needTitle && !needBody && name.Contains("blank"))
                    score += 10;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = candidate.Index;
                }
            }
            return bestIndex;
        }

        // ---- snapshot classification -------------------------------------

        public enum SnapshotNeed
        {
            None = 0,
            ShapeState,     // restore changed fields of an existing shape
            TableState,     // restore table dimensions + cell texts
            SlideState,     // restore changed slide/presentation fields
            CreatedShape,   // delete the shape this change creates
            DeletedShape    // evidence only: cannot faithfully recreate
        }

        /// <summary>Which before-snapshot a PowerPoint capability needs so
        /// Reject can revert exactly that change. Capabilities not listed
        /// (animation, transition, section, slide delete/duplicate/move)
        /// honestly have no snapshot yet and keep Reject disabled.</summary>
        public static SnapshotNeed Classify(string capability)
        {
            switch ((capability ?? "").Trim().ToLowerInvariant())
            {
                case "shape.position":
                case "shape.format":
                case "shape.zorder":
                case "shape.align":
                case "shape.rename":
                case "shape.rotate":
                case "shape.lock_aspect":
                case "shape.transparency":
                case "shape.line_weight":
                case "shape.shadow":
                case "shape.visible":
                case "shape.flip_horizontal":
                case "shape.flip_vertical":
                case "text.font":
                case "text.paragraph":
                case "text.bullets":
                case "text.autofit":
                case "text.margins":
                case "hyperlink.add":
                case "table.cell_format":
                case "shape.alt_text":
                case "picture.crop":
                case "text.direction":
                case "chart.title":
                case "chart.legend":
                case "chart.type":
                case "chart.data_labels":
                    return SnapshotNeed.ShapeState;
                case "table.add_row":
                case "table.add_column":
                case "table.delete_row":
                case "table.delete_column":
                case "table.banding":
                case "table.row_height":
                case "table.column_width":
                    return SnapshotNeed.TableState;
                case "slide.background":
                case "slide.follow_master_background":
                case "slide.layout":
                case "slide.layout_by_name":
                case "slide.follow_master_graphics":
                case "slide.footer":
                case "slide.slide_number":
                case "notes.direction":
                case "slide.hidden":
                case "presentation.size":
                    return SnapshotNeed.SlideState;
                case "shape.textbox":
                case "shape.add":
                case "shape.duplicate":
                case "table.add":
                case "line.add":
                case "connector.add":
                case "picture.insert":
                case "chart.insert":
                    return SnapshotNeed.CreatedShape;
                case "shape.delete":
                    return SnapshotNeed.DeletedShape;
                default:
                    return SnapshotNeed.None;
            }
        }

        /// <summary>The shape-state fields a capability can change, given
        /// its arguments. Revert restores exactly these fields (never
        /// clobbering later unrelated edits) and the after-guard compares
        /// exactly these fields.</summary>
        public static List<string> ShapeChangedFields(string capability, JObject args)
        {
            var fields = new List<string>();
            args = args ?? new JObject();
            switch ((capability ?? "").Trim().ToLowerInvariant())
            {
                case "shape.position":
                    if (HasArg(args, "left")) fields.Add("Left");
                    if (HasArg(args, "top")) fields.Add("Top");
                    if (HasArg(args, "width")) fields.Add("Width");
                    if (HasArg(args, "height")) fields.Add("Height");
                    break;
                case "shape.align":
                    // Aligning against the slide moves one axis only.
                    string alignment = ArgString(args, "alignment", "left")
                        .Trim().ToLowerInvariant();
                    fields.Add(alignment == "top" || alignment == "middle" ||
                               alignment == "bottom" ? "Top" : "Left");
                    break;
                case "shape.format":
                    if (ArgString(args, "fillColor", "").Length > 0)
                    { fields.Add("FillType"); fields.Add("FillColorOle"); }
                    if (ArgString(args, "lineColor", "").Length > 0)
                    { fields.Add("LineVisible"); fields.Add("LineColorOle"); }
                    if (ArgString(args, "fontColor", "").Length > 0)
                        fields.Add("FontColorOle");
                    if (HasArg(args, "fontSize")) fields.Add("FontSize");
                    if (HasArg(args, "bold")) fields.Add("Bold");
                    break;
                case "shape.zorder": fields.Add("ZOrderPosition"); break;
                case "shape.rename": fields.Add("Name"); break;
                case "shape.rotate": fields.Add("Rotation"); break;
                case "shape.lock_aspect": fields.Add("LockAspect"); break;
                case "shape.transparency":
                    fields.Add("FillTransparency");
                    break;
                case "shape.line_weight": fields.Add("LineWeight"); break;
                case "shape.shadow": fields.Add("ShadowVisible"); break;
                case "shape.visible": fields.Add("Visible"); break;
                case "shape.flip_horizontal": fields.Add("HorizontalFlip"); break;
                case "shape.flip_vertical": fields.Add("VerticalFlip"); break;
                case "text.font":
                    if (ArgString(args, "name", "").Length > 0)
                    {
                        fields.Add("FontName");
                        fields.Add("FontNameComplexScript");
                    }
                    if (HasArg(args, "size")) fields.Add("FontSize");
                    if (HasArg(args, "bold")) fields.Add("Bold");
                    if (HasArg(args, "italic")) fields.Add("Italic");
                    if (ArgString(args, "color", "").Length > 0)
                        fields.Add("FontColorOle");
                    break;
                case "text.paragraph": fields.Add("Alignment"); break;
                case "text.bullets": fields.Add("BulletVisible"); break;
                case "text.autofit": fields.Add("AutoSize"); break;
                case "text.margins":
                    if (HasArg(args, "left")) fields.Add("MarginLeft");
                    if (HasArg(args, "right")) fields.Add("MarginRight");
                    if (HasArg(args, "top")) fields.Add("MarginTop");
                    if (HasArg(args, "bottom")) fields.Add("MarginBottom");
                    break;
                case "hyperlink.add": fields.Add("HyperlinkAddress"); break;
                case "table.cell_format":
                    if (ArgString(args, "fillColor", "").Length > 0)
                    { fields.Add("FillType"); fields.Add("FillColorOle"); }
                    if (ArgString(args, "fontColor", "").Length > 0)
                        fields.Add("FontColorOle");
                    if (HasArg(args, "fontSize")) fields.Add("FontSize");
                    if (HasArg(args, "bold")) fields.Add("Bold");
                    break;
                case "shape.alt_text": fields.Add("AlternativeText"); break;
                case "picture.crop":
                    if (HasArg(args, "left")) fields.Add("CropLeft");
                    if (HasArg(args, "right")) fields.Add("CropRight");
                    if (HasArg(args, "top")) fields.Add("CropTop");
                    if (HasArg(args, "bottom")) fields.Add("CropBottom");
                    break;
                case "text.direction":
                    fields.Add("Alignment"); fields.Add("TextDirection");
                    break;
                case "chart.title":
                    fields.Add("ChartHasTitle"); fields.Add("ChartTitle");
                    break;
                case "chart.legend":
                    // A position-only call also shows the legend.
                    if (HasArg(args, "visible") ||
                        ArgString(args, "position", "").Length > 0)
                        fields.Add("ChartHasLegend");
                    if (ArgString(args, "position", "").Length > 0)
                        fields.Add("ChartLegendPosition");
                    break;
                case "chart.type": fields.Add("ChartType"); break;
                case "chart.data_labels":
                    fields.Add("ChartDataLabels"); break;
            }
            return fields;
        }

        public static List<string> SlideChangedFields(string capability)
        {
            var fields = new List<string>();
            switch ((capability ?? "").Trim().ToLowerInvariant())
            {
                case "slide.background":
                    fields.Add("FollowMasterBackground");
                    fields.Add("BackgroundFillType");
                    fields.Add("BackgroundColorOle");
                    break;
                case "slide.follow_master_background":
                    fields.Add("FollowMasterBackground");
                    break;
                case "slide.layout":
                case "slide.layout_by_name":
                    fields.Add("LayoutName"); fields.Add("LayoutIndex");
                    break;
                case "slide.follow_master_graphics":
                    fields.Add("FollowMasterGraphics");
                    break;
                case "slide.footer":
                    fields.Add("FooterVisible"); fields.Add("FooterText");
                    break;
                case "slide.slide_number":
                    fields.Add("SlideNumberVisible");
                    break;
                case "notes.direction":
                    fields.Add("NotesAlignment");
                    fields.Add("NotesTextDirection");
                    break;
                case "slide.hidden": fields.Add("Hidden"); break;
                case "presentation.size":
                    fields.Add("SlideWidth"); fields.Add("SlideHeight");
                    break;
            }
            return fields;
        }

        // ---- expected after-state (the revert guard) ---------------------

        /// <summary>Expected shape state after the capability applies,
        /// computed from the before-state and the exact arguments. The
        /// adapter stores this as the guard: if the live shape no longer
        /// matches it on the changed fields, the user edited it since and
        /// revert must refuse. Colour fields are left to the adapter,
        /// which converts #RRGGBB to the OLE value PowerPoint reports;
        /// here they are marked with the requested hex so a missing
        /// conversion can never silently pass the guard.</summary>
        public static JournalPptShapeState ExpectedShapeAfter(
            JournalPptShapeState before, string capability, JObject args)
        {
            var after = CloneShape(before);
            if (after == null) return null;
            args = args ?? new JObject();
            switch ((capability ?? "").Trim().ToLowerInvariant())
            {
                case "shape.position":
                    if (HasArg(args, "left")) after.Left = ArgDouble(args, "left", after.Left);
                    if (HasArg(args, "top")) after.Top = ArgDouble(args, "top", after.Top);
                    if (HasArg(args, "width")) after.Width = ArgDouble(args, "width", after.Width);
                    if (HasArg(args, "height")) after.Height = ArgDouble(args, "height", after.Height);
                    break;
                case "shape.format":
                    if (ArgString(args, "fillColor", "").Length > 0)
                        after.FillColorOle = ArgString(args, "fillColor", "");
                    if (ArgString(args, "lineColor", "").Length > 0)
                        after.LineColorOle = ArgString(args, "lineColor", "");
                    if (ArgString(args, "fontColor", "").Length > 0)
                        after.FontColorOle = ArgString(args, "fontColor", "");
                    if (HasArg(args, "fontSize"))
                        after.FontSize = ClampFontSize(ArgDouble(args, "fontSize", 18));
                    if (HasArg(args, "bold"))
                        after.Bold = ArgBool(args, "bold", false) ? 1 : 0;
                    break;
                case "shape.rename":
                    // Apply trims; an untrimmed expectation made
                    // Reject refuse a rename nobody edited.
                    after.Name = ArgString(args, "name", "Shape").Trim();
                    break;
                case "shape.rotate":
                    after.Rotation = ArgDouble(args, "degrees", 0);
                    break;
                case "shape.lock_aspect":
                    after.LockAspect = ArgBool(args, "locked", true) ? 1 : 0;
                    break;
                case "shape.transparency":
                    after.FillTransparency = ArgDouble(args, "value", 0);
                    break;
                case "shape.line_weight":
                    after.LineWeight = ArgDouble(args, "weight", 1);
                    break;
                case "shape.shadow":
                    after.ShadowVisible = ArgBool(args, "visible", true) ? 1 : 0;
                    break;
                case "shape.visible":
                    after.Visible = ArgBool(args, "visible", true) ? 1 : 0;
                    break;
                case "shape.flip_horizontal":
                    after.HorizontalFlip = Flip(after.HorizontalFlip);
                    break;
                case "shape.flip_vertical":
                    after.VerticalFlip = Flip(after.VerticalFlip);
                    break;
                case "text.font":
                    if (ArgString(args, "name", "").Length > 0)
                    {
                        after.FontName = ArgString(args, "name", "");
                        after.FontNameComplexScript =
                            ArgString(args, "name", "");
                    }
                    if (HasArg(args, "size"))
                        after.FontSize = ArgDouble(args, "size", 18);
                    if (HasArg(args, "bold"))
                        after.Bold = ArgBool(args, "bold", false) ? 1 : 0;
                    if (HasArg(args, "italic"))
                        after.Italic = ArgBool(args, "italic", false) ? 1 : 0;
                    if (ArgString(args, "color", "").Length > 0)
                        after.FontColorOle = ArgString(args, "color", "");
                    break;
                case "text.paragraph":
                    after.Alignment = AlignmentValue(
                        ArgString(args, "alignment", "left"));
                    break;
                case "text.bullets":
                    after.BulletVisible = ArgBool(args, "enabled", true) ? 1 : 0;
                    break;
                case "text.autofit":
                    after.AutoSize = AutoSizeValue(ArgString(args, "mode", "none"));
                    break;
                case "text.margins":
                    // Partial: omitted margins keep their before
                    // values, exactly as Apply now writes only the
                    // supplied ones (picture.crop parity).
                    if (HasArg(args, "left"))
                        after.MarginLeft = ArgDouble(args, "left", 7.2);
                    if (HasArg(args, "right"))
                        after.MarginRight = ArgDouble(args, "right", 7.2);
                    if (HasArg(args, "top"))
                        after.MarginTop = ArgDouble(args, "top", 3.6);
                    if (HasArg(args, "bottom"))
                        after.MarginBottom = ArgDouble(args, "bottom", 3.6);
                    break;
                case "hyperlink.add":
                    // Apply stores ValidateHyperlinkUrl's trimmed value;
                    // the guard must expect that, not the raw argument.
                    after.HyperlinkAddress =
                        ArgString(args, "url", "").Trim();
                    break;
                case "table.cell_format":
                    if (ArgString(args, "fillColor", "").Length > 0)
                        after.FillColorOle = ArgString(args, "fillColor", "");
                    if (ArgString(args, "fontColor", "").Length > 0)
                        after.FontColorOle = ArgString(args, "fontColor", "");
                    if (HasArg(args, "fontSize"))
                        after.FontSize = ArgDouble(args, "fontSize", 14);
                    if (HasArg(args, "bold"))
                        after.Bold = ArgBool(args, "bold", false) ? 1 : 0;
                    break;
                case "shape.alt_text":
                    after.AlternativeText = ArgString(args, "altText", "").Trim();
                    break;
                case "picture.crop":
                    if (HasArg(args, "left"))
                        after.CropLeft = ArgDouble(args, "left", after.CropLeft);
                    if (HasArg(args, "right"))
                        after.CropRight = ArgDouble(args, "right", after.CropRight);
                    if (HasArg(args, "top"))
                        after.CropTop = ArgDouble(args, "top", after.CropTop);
                    if (HasArg(args, "bottom"))
                        after.CropBottom = ArgDouble(args, "bottom", after.CropBottom);
                    break;
                case "text.direction":
                {
                    string direction = DirectionArg(args);
                    if (direction == "auto")
                    {
                        // Resolved from the live text by the adapter,
                        // which stamps the concrete expectation; the -2
                        // sentinel can never satisfy the guard by itself.
                        after.Alignment = -2;
                        after.TextDirection = -2;
                    }
                    else
                    {
                        after.TextDirection = direction == "rtl" ? 1 : 0;
                        after.Alignment = direction == "rtl" ? 3 : 1;
                    }
                    break;
                }
                case "chart.title":
                {
                    string title = ArgString(args, "title", "").Trim();
                    after.ChartHasTitle = title.Length > 0 ? 1 : 0;
                    after.ChartTitle = title;
                    break;
                }
                case "chart.legend":
                    if (HasArg(args, "visible"))
                        after.ChartHasLegend =
                            ArgBool(args, "visible", true) ? 1 : 0;
                    else if (ArgString(args, "position", "")
                            .Trim().Length > 0)
                        after.ChartHasLegend = 1;
                    if (ArgString(args, "position", "").Trim().Length > 0)
                        after.ChartLegendPosition = LegendPositionValue(
                            ArgString(args, "position", "").Trim());
                    break;
                case "chart.type":
                    after.ChartType = ChartTypeValue(
                        ArgString(args, "type", ""));
                    break;
                case "chart.data_labels":
                    after.ChartDataLabels =
                        ArgBool(args, "visible", true) ? 1 : 0;
                    break;
                // shape.align / shape.zorder: the exact landing value is
                // only known to PowerPoint, so the guard for those is
                // "still differs from before" (see GuardMatchesShape).
            }
            return after;
        }

        /// <summary>PpParagraphAlignment values (COM enum, stable):
        /// left=1, center=2, right=3, justify=4.</summary>
        public static int AlignmentValue(string alignment)
        {
            switch ((alignment ?? "").Trim().ToLowerInvariant())
            {
                case "center": return 2;
                case "right": return 3;
                case "justify": return 4;
                default: return 1;
            }
        }

        /// <summary>MsoAutoSize values: none=0, shapeToFitText=1,
        /// textToFitShape=2. The capability's "shrink" maps to
        /// textToFitShape and "shapeToFit" to shapeToFitText.</summary>
        public static int AutoSizeValue(string mode)
        {
            switch ((mode ?? "").Trim().ToLowerInvariant())
            {
                case "shrink": return 2;
                case "shapetofit": return 1;
                default: return 0;
            }
        }

        private static int Flip(int value)
        {
            return value == 1 ? 0 : value == 0 ? 1 : -1;
        }

        private static double ClampFontSize(double requested)
        {
            // Mirrors DesignSystem.Ppt.ClampFontSize, which shape.format
            // applies; the guard must expect the clamped value.
            if (double.IsNaN(requested) || requested <= 0) return 20;
            return Math.Max(18, Math.Min(96, requested));
        }

        // ---- guard comparison ---------------------------------------------

        /// <summary>True when the live shape still matches the expected
        /// after-state on every changed field. Align/zorder landing
        /// values are PowerPoint's, so the adapter stamps the exact
        /// live after-state post-apply and the guard compares against
        /// that stamp: a later user move refuses instead of being
        /// erased, and a no-op align (after == before) passes as a
        /// harmless restore. Unknown (-1/null) captured values never
        /// match: a guard we cannot verify must refuse, not guess.</summary>
        public static bool GuardMatchesShape(JournalPptShapeState live,
            JournalPptShapeState before, JournalPptShapeState expectedAfter,
            IList<string> changedFields, string capability)
        {
            if (live == null || before == null || expectedAfter == null ||
                changedFields == null || changedFields.Count == 0)
                return false;
            foreach (string field in changedFields)
            {
                if (!ShapeFieldEquals(live, expectedAfter, field))
                    return false;
            }
            return true;
        }

        public static bool ShapeFieldEquals(JournalPptShapeState a,
            JournalPptShapeState b, string field)
        {
            if (a == null || b == null) return false;
            switch (field)
            {
                case "Name": return TextEquals(a.Name, b.Name);
                case "Left": return Near(a.Left, b.Left);
                case "Top": return Near(a.Top, b.Top);
                case "Width": return Near(a.Width, b.Width);
                case "Height": return Near(a.Height, b.Height);
                case "Rotation": return NearAngle(a.Rotation, b.Rotation);
                case "Visible": return TriEquals(a.Visible, b.Visible);
                case "LockAspect": return TriEquals(a.LockAspect, b.LockAspect);
                case "ShadowVisible": return TriEquals(a.ShadowVisible, b.ShadowVisible);
                case "BulletVisible": return TriEquals(a.BulletVisible, b.BulletVisible);
                case "HorizontalFlip": return TriEquals(a.HorizontalFlip, b.HorizontalFlip);
                case "VerticalFlip": return TriEquals(a.VerticalFlip, b.VerticalFlip);
                case "LineVisible": return TriEquals(a.LineVisible, b.LineVisible);
                case "FillType": return a.FillType >= 0 && a.FillType == b.FillType;
                case "FillColorOle": return ColorEquals(a.FillColorOle, b.FillColorOle);
                case "LineColorOle": return ColorEquals(a.LineColorOle, b.LineColorOle);
                case "FontColorOle": return ColorEquals(a.FontColorOle, b.FontColorOle);
                case "FillTransparency":
                    return a.FillTransparency >= 0 && Near(a.FillTransparency, b.FillTransparency);
                case "LineWeight":
                    return a.LineWeight >= 0 && Near(a.LineWeight, b.LineWeight);
                case "FontName": return TextEquals(a.FontName, b.FontName);
                case "FontNameComplexScript":
                    return TextEquals(a.FontNameComplexScript,
                        b.FontNameComplexScript);
                case "FontSize":
                    return a.FontSize > 0 && Near(a.FontSize, b.FontSize);
                case "Bold": return TriEquals(a.Bold, b.Bold);
                case "Italic": return TriEquals(a.Italic, b.Italic);
                case "Alignment":
                    return a.Alignment >= 0 && a.Alignment == b.Alignment;
                case "AutoSize":
                    return a.AutoSize >= 0 && a.AutoSize == b.AutoSize;
                case "MarginLeft": return a.MarginLeft >= 0 && Near(a.MarginLeft, b.MarginLeft);
                case "MarginRight": return a.MarginRight >= 0 && Near(a.MarginRight, b.MarginRight);
                case "MarginTop": return a.MarginTop >= 0 && Near(a.MarginTop, b.MarginTop);
                case "MarginBottom": return a.MarginBottom >= 0 && Near(a.MarginBottom, b.MarginBottom);
                case "ZOrderPosition":
                    return a.ZOrderPosition > 0 && a.ZOrderPosition == b.ZOrderPosition;
                case "HyperlinkAddress":
                    return a.HyperlinkAddress != null && b.HyperlinkAddress != null &&
                        string.Equals(a.HyperlinkAddress, b.HyperlinkAddress,
                            StringComparison.Ordinal);
                case "AlternativeText":
                    return a.AlternativeText != null && b.AlternativeText != null &&
                        SameText(a.AlternativeText, b.AlternativeText);
                case "TextDirection":
                    return TriEquals(a.TextDirection, b.TextDirection);
                case "CropLeft":
                    return a.CropLeft >= 0 && Near(a.CropLeft, b.CropLeft);
                case "CropRight":
                    return a.CropRight >= 0 && Near(a.CropRight, b.CropRight);
                case "CropTop":
                    return a.CropTop >= 0 && Near(a.CropTop, b.CropTop);
                case "CropBottom":
                    return a.CropBottom >= 0 && Near(a.CropBottom, b.CropBottom);
                case "ChartTitle":
                    return a.ChartTitle != null && b.ChartTitle != null &&
                        SameText(a.ChartTitle, b.ChartTitle);
                case "ChartHasTitle":
                    return TriEquals(a.ChartHasTitle, b.ChartHasTitle);
                case "ChartHasLegend":
                    return TriEquals(a.ChartHasLegend, b.ChartHasLegend);
                case "ChartDataLabels":
                    return TriEquals(a.ChartDataLabels, b.ChartDataLabels);
                case "ChartType":
                    return a.ChartType != 0 && a.ChartType == b.ChartType;
                case "ChartLegendPosition":
                    return a.ChartLegendPosition != 0 &&
                        a.ChartLegendPosition == b.ChartLegendPosition;
                default: return false;
            }
        }

        private static bool TriEquals(int a, int b)
        {
            return a >= 0 && a == b;
        }

        private static bool TextEquals(string a, string b)
        {
            return !string.IsNullOrEmpty(a) &&
                string.Equals(a, b, StringComparison.Ordinal);
        }

        /// <summary>Colour equality where null/empty is the captured
        /// no-fill state: restoring no-fill verified live null
        /// against before null through TextEquals, which requires
        /// non-empty — revert reported read-back failure after
        /// succeeding, and retry then failed the after-guard.</summary>
        private static bool ColorEquals(string a, string b)
        {
            if (string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b))
                return true;
            return TextEquals(a, b);
        }

        private static bool Near(double a, double b)
        {
            // COM points round-trip through float; half a point of slack
            // absorbs that without accepting a real user move.
            return Math.Abs(a - b) <= 0.5;
        }

        private static bool NearAngle(double a, double b)
        {
            double diff = Math.Abs((a - b) % 360.0);
            if (diff > 180.0) diff = 360.0 - diff;
            return diff <= 0.5;
        }

        // ---- slide-state guard --------------------------------------------

        public static JournalPptSlideState ExpectedSlideAfter(
            JournalPptSlideState before, string capability, JObject args)
        {
            var after = CloneSlide(before);
            if (after == null) return null;
            args = args ?? new JObject();
            switch ((capability ?? "").Trim().ToLowerInvariant())
            {
                case "slide.background":
                    after.FollowMasterBackground = 0;
                    after.BackgroundColorOle = ArgString(args, "color", "");
                    break;
                case "slide.follow_master_background":
                    after.FollowMasterBackground =
                        ArgBool(args, "enabled", true) ? 1 : 0;
                    break;
                case "slide.layout":
                    // Layout name is resolved by the adapter from the
                    // index; index alone is the pure expectation.
                    after.LayoutIndex = ArgInt(args, "layoutIndex", 1);
                    after.LayoutName = null;
                    break;
                case "slide.layout_by_name":
                    // Name is the pure expectation; the adapter stamps
                    // the resolved index (0 = unresolved, guard refuses).
                    after.LayoutName = ArgString(args, "name", "").Trim();
                    after.LayoutIndex = 0;
                    break;
                case "slide.follow_master_graphics":
                    after.FollowMasterGraphics =
                        ArgBool(args, "enabled", true) ? 1 : 0;
                    break;
                case "slide.footer":
                    after.FooterText = ArgString(args, "text", "");
                    // Mirrors apply: visible defaults to "has text".
                    after.FooterVisible = HasArg(args, "visible")
                        ? (ArgBool(args, "visible", true) ? 1 : 0)
                        : (after.FooterText.Length > 0 ? 1 : 0);
                    break;
                case "slide.slide_number":
                    after.SlideNumberVisible =
                        ArgBool(args, "visible", true) ? 1 : 0;
                    break;
                case "notes.direction":
                {
                    string direction = DirectionArg(args);
                    if (direction == "auto")
                    {
                        after.NotesAlignment = -2;
                        after.NotesTextDirection = -2;
                    }
                    else
                    {
                        after.NotesTextDirection = direction == "rtl" ? 1 : 0;
                        after.NotesAlignment = direction == "rtl" ? 3 : 1;
                    }
                    break;
                }
                case "slide.hidden":
                    after.Hidden = ArgBool(args, "hidden", true) ? 1 : 0;
                    break;
                case "presentation.size":
                    after.SlideWidth = ArgDouble(args, "width", 960);
                    after.SlideHeight = ArgDouble(args, "height", 540);
                    break;
            }
            return after;
        }

        public static bool GuardMatchesSlide(JournalPptSlideState live,
            JournalPptSlideState expectedAfter, IList<string> changedFields)
        {
            if (live == null || expectedAfter == null ||
                changedFields == null || changedFields.Count == 0)
                return false;
            foreach (string field in changedFields)
            {
                switch (field)
                {
                    case "FollowMasterBackground":
                        if (!TriEquals(live.FollowMasterBackground,
                                expectedAfter.FollowMasterBackground))
                            return false;
                        break;
                    case "BackgroundFillType":
                        // Solid fill is MsoFillType.msoFillSolid = 1; the
                        // adapter sets the expectation, pure code only
                        // compares when an expectation was recorded.
                        if (expectedAfter.BackgroundFillType >= 0 &&
                            live.BackgroundFillType != expectedAfter.BackgroundFillType)
                            return false;
                        break;
                    case "BackgroundColorOle":
                        if (!ColorEquals(live.BackgroundColorOle,
                                expectedAfter.BackgroundColorOle))
                            return false;
                        break;
                    case "LayoutName":
                        if (expectedAfter.LayoutName != null &&
                            !TextEquals(live.LayoutName, expectedAfter.LayoutName))
                            return false;
                        break;
                    case "LayoutIndex":
                        if (live.LayoutIndex < 1 ||
                            live.LayoutIndex != expectedAfter.LayoutIndex)
                            return false;
                        break;
                    case "Hidden":
                        if (!TriEquals(live.Hidden, expectedAfter.Hidden))
                            return false;
                        break;
                    case "FollowMasterGraphics":
                        if (!TriEquals(live.FollowMasterGraphics,
                                expectedAfter.FollowMasterGraphics))
                            return false;
                        break;
                    case "FooterVisible":
                        if (!TriEquals(live.FooterVisible,
                                expectedAfter.FooterVisible))
                            return false;
                        break;
                    case "FooterText":
                        if (live.FooterText == null ||
                            expectedAfter.FooterText == null ||
                            !SameText(live.FooterText,
                                expectedAfter.FooterText))
                            return false;
                        break;
                    case "SlideNumberVisible":
                        if (!TriEquals(live.SlideNumberVisible,
                                expectedAfter.SlideNumberVisible))
                            return false;
                        break;
                    case "NotesAlignment":
                        if (live.NotesAlignment < 0 ||
                            live.NotesAlignment !=
                                expectedAfter.NotesAlignment)
                            return false;
                        break;
                    case "NotesTextDirection":
                        if (!TriEquals(live.NotesTextDirection,
                                expectedAfter.NotesTextDirection))
                            return false;
                        break;
                    case "SlideWidth":
                        if (!Near(live.SlideWidth, expectedAfter.SlideWidth))
                            return false;
                        break;
                    case "SlideHeight":
                        if (!Near(live.SlideHeight, expectedAfter.SlideHeight))
                            return false;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        /// <summary>A slide background can only be restored faithfully
        /// when it followed the master, or was a solid colour / no fill.
        /// Gradient/picture/pattern backgrounds are evidence-only.</summary>
        public static bool CanRestoreSlideBackground(JournalPptSlideState before)
        {
            if (before == null) return false;
            if (before.FollowMasterBackground == 1) return true;
            // MsoFillType: msoFillSolid=1, msoFillBackground=5.
            if (before.BackgroundFillType == 5) return true;
            return before.BackgroundFillType == 1 &&
                   !string.IsNullOrEmpty(before.BackgroundColorOle);
        }

        // ---- table-state expectation / guard -------------------------------

        /// <summary>Expected table after add/delete row/column: dimensions
        /// and the surviving cell texts in row-major order. Added row/
        /// column cells are expected empty; the adapter appends at the
        /// end (Rows.Add()/Columns.Add() with no argument).</summary>
        public static JournalPptTableState ExpectedTableAfter(
            JournalPptTableState before, string capability, JObject args)
        {
            if (before == null || before.CellTexts == null) return null;
            args = args ?? new JObject();
            string cap = (capability ?? "").Trim().ToLowerInvariant();
            int rows = before.Rows, cols = before.Columns;
            var texts = new List<string>(before.CellTexts);
            switch (cap)
            {
                case "table.add_row":
                    rows++;
                    for (int c = 0; c < cols; c++) texts.Add("");
                    break;
                case "table.add_column":
                    cols++;
                    var widened = new List<string>();
                    for (int r = 0; r < rows; r++)
                    {
                        for (int c = 0; c < before.Columns; c++)
                            widened.Add(CellAt(texts, before.Columns, r, c));
                        widened.Add("");
                    }
                    texts = widened;
                    break;
                case "table.delete_row":
                {
                    int row = ArgInt(args, "row", 1);
                    if (row < 1 || row > rows) return null;
                    var kept = new List<string>();
                    for (int r = 0; r < rows; r++)
                    {
                        if (r == row - 1) continue;
                        for (int c = 0; c < cols; c++)
                            kept.Add(CellAt(texts, cols, r, c));
                    }
                    rows--;
                    texts = kept;
                    break;
                }
                case "table.delete_column":
                {
                    int column = ArgInt(args, "column", 1);
                    if (column < 1 || column > cols) return null;
                    var kept = new List<string>();
                    for (int r = 0; r < rows; r++)
                        for (int c = 0; c < cols; c++)
                        {
                            if (c == column - 1) continue;
                            kept.Add(CellAt(texts, cols, r, c));
                        }
                    cols--;
                    texts = kept;
                    break;
                }
                case "table.banding":
                case "table.row_height":
                case "table.column_width":
                    // Dimensions and cell texts are unchanged; the
                    // banding flags / row heights / column widths in
                    // the returned state carry the expectation.
                    break;
                default:
                    return null;
            }
            var expected = new JournalPptTableState
            {
                Rows = rows,
                Columns = cols,
                CellTexts = texts,
                RowHeights = null,
                ColumnWidths = null,
                HorzBanding = before.HorzBanding,
                VertBanding = before.VertBanding,
                FirstRow = before.FirstRow,
                LastRow = before.LastRow,
                FirstColumn = before.FirstColumn,
                LastColumn = before.LastColumn
            };
            if (cap == "table.banding")
            {
                if (HasArg(args, "horizontal"))
                    expected.HorzBanding = ArgBool(args, "horizontal", true) ? 1 : 0;
                if (HasArg(args, "vertical"))
                    expected.VertBanding = ArgBool(args, "vertical", false) ? 1 : 0;
                if (HasArg(args, "firstRow"))
                    expected.FirstRow = ArgBool(args, "firstRow", true) ? 1 : 0;
                if (HasArg(args, "lastRow"))
                    expected.LastRow = ArgBool(args, "lastRow", false) ? 1 : 0;
                if (HasArg(args, "firstColumn"))
                    expected.FirstColumn = ArgBool(args, "firstColumn", false) ? 1 : 0;
                if (HasArg(args, "lastColumn"))
                    expected.LastColumn = ArgBool(args, "lastColumn", false) ? 1 : 0;
            }
            if (cap == "table.row_height")
            {
                int row = ArgInt(args, "row", 1);
                if (row < 1 || row > rows || before.RowHeights == null ||
                    before.RowHeights.Count != rows) return null;
                expected.RowHeights = new List<double>(before.RowHeights);
                expected.RowHeights[row - 1] = ArgDouble(args, "height", 0);
                if (before.ColumnWidths != null)
                    expected.ColumnWidths =
                        new List<double>(before.ColumnWidths);
            }
            if (cap == "table.column_width")
            {
                int column = ArgInt(args, "column", 1);
                if (column < 1 || column > cols ||
                    before.ColumnWidths == null ||
                    before.ColumnWidths.Count != cols) return null;
                expected.ColumnWidths =
                    new List<double>(before.ColumnWidths);
                expected.ColumnWidths[column - 1] =
                    ArgDouble(args, "width", 0);
                if (before.RowHeights != null)
                    expected.RowHeights = new List<double>(before.RowHeights);
            }
            return expected;
        }

        /// <summary>Live table must still be exactly the expected
        /// after-state (dimensions + every cell text) before revert
        /// touches it; any later user edit refuses the revert.</summary>
        public static bool GuardMatchesTable(JournalPptTableState live,
            JournalPptTableState expectedAfter)
        {
            if (live == null || expectedAfter == null ||
                live.CellTexts == null || expectedAfter.CellTexts == null)
                return false;
            if (live.Rows != expectedAfter.Rows ||
                live.Columns != expectedAfter.Columns ||
                live.CellTexts.Count != expectedAfter.CellTexts.Count)
                return false;
            for (int i = 0; i < live.CellTexts.Count; i++)
                if (!SameText(live.CellTexts[i], expectedAfter.CellTexts[i]))
                    return false;
            // Banding flags guard only when an expectation was recorded
            // (add/delete row/column expectations copy the before flags,
            // so a later banding edit also refuses those reverts).
            if (!FlagMatches(live.HorzBanding, expectedAfter.HorzBanding) ||
                !FlagMatches(live.VertBanding, expectedAfter.VertBanding) ||
                !FlagMatches(live.FirstRow, expectedAfter.FirstRow) ||
                !FlagMatches(live.LastRow, expectedAfter.LastRow) ||
                !FlagMatches(live.FirstColumn, expectedAfter.FirstColumn) ||
                !FlagMatches(live.LastColumn, expectedAfter.LastColumn))
                return false;
            // Row heights are minimums, not exact values: apply
            // verifies Height >= requested-0.5 because PowerPoint
            // auto-grows a row to fit its text (and a narrowed
            // column rewraps text taller). Demanding the requested
            // height exactly made Reject refuse forever on an
            // untouched table. A row shrunk below the expectation
            // is a real later edit and still refuses. Column widths
            // do not auto-grow, so they stay exact.
            if (!HeightsMatch(live.RowHeights, expectedAfter.RowHeights) ||
                !SizesMatch(live.ColumnWidths, expectedAfter.ColumnWidths))
                return false;
            return true;
        }

        private static bool FlagMatches(int live, int expected)
        {
            return expected < 0 || (live >= 0 && live == expected);
        }

        private static bool HeightsMatch(List<double> live,
                                         List<double> expected)
        {
            if (expected == null) return true;
            if (live == null || live.Count != expected.Count) return false;
            for (int i = 0; i < expected.Count; i++)
            {
                if (expected[i] < 0) continue; // unknown before-size
                if (live[i] < 0 || live[i] < expected[i] - 0.5)
                    return false;
            }
            return true;
        }

        private static bool SizesMatch(List<double> live,
                                       List<double> expected)
        {
            if (expected == null) return true;
            if (live == null || live.Count != expected.Count) return false;
            for (int i = 0; i < expected.Count; i++)
            {
                if (expected[i] < 0) continue; // unknown before-size
                if (live[i] < 0 || !Near(live[i], expected[i]))
                    return false;
            }
            return true;
        }

        /// <summary>What a table revert may restore, by capability.
        /// Restoring every before width/height for banding/add-row
        /// clobbered size edits the user made after apply (the
        /// after-guard ignores sizes there, so they were neither
        /// guarded nor disclosed). Only the size dimension the
        /// change itself owned is restored; a deleted row/column
        /// restores only its own re-added size.</summary>
        public sealed class TableRestore
        {
            public bool RestoreWidths;
            public bool RestoreHeights;
            public bool RestoreBanding;
        }

        public static TableRestore TableRestorePlan(string capability)
        {
            string cap = (capability ?? "").Trim().ToLowerInvariant();
            return new TableRestore
            {
                RestoreWidths = cap == "table.column_width" ||
                    cap == "table.delete_column",
                RestoreHeights = cap == "table.row_height" ||
                    cap == "table.delete_row",
                RestoreBanding = cap == "table.banding"
            };
        }

        /// <summary>Exact read-back of a table revert, separate from
        /// the after-guard: guard semantics (heights as minimums,
        /// unknown flags/sizes skipped) reported success when a
        /// row stayed at its auto-grown 40 against before=10, or a
        /// banding flag was never restored. Owned fields must match
        /// exactly (height within float slack); unowned sizes are
        /// the user's and are not verified.</summary>
        public static bool VerifyRestoredTable(
            JournalPptTableState live, JournalPptTableState before,
            string capability, int restoredRow = 0,
            int restoredColumn = 0)
        {
            if (live == null || before == null ||
                live.CellTexts == null || before.CellTexts == null)
                return false;
            if (live.Rows != before.Rows ||
                live.Columns != before.Columns ||
                live.CellTexts.Count != before.CellTexts.Count)
                return false;
            for (int i = 0; i < live.CellTexts.Count; i++)
                if (!SameText(live.CellTexts[i], before.CellTexts[i]))
                    return false;
            var plan = TableRestorePlan(capability);
            if (plan.RestoreBanding)
            {
                if (!ExactFlag(live.HorzBanding, before.HorzBanding) ||
                    !ExactFlag(live.VertBanding, before.VertBanding) ||
                    !ExactFlag(live.FirstRow, before.FirstRow) ||
                    !ExactFlag(live.LastRow, before.LastRow) ||
                    !ExactFlag(live.FirstColumn, before.FirstColumn) ||
                    !ExactFlag(live.LastColumn, before.LastColumn))
                    return false;
            }
            // delete_row/column restores only the re-added size;
            // other sizes are the user's later edits.
            string cap = (capability ?? "").Trim().ToLowerInvariant();
            if (plan.RestoreHeights &&
                !ExactSizes(live.RowHeights, before.RowHeights,
                    (cap == "table.delete_row" || cap == "table.row_height") ? restoredRow : 0))
                return false;
            if (plan.RestoreWidths &&
                !ExactSizes(live.ColumnWidths, before.ColumnWidths,
                    (cap == "table.delete_column" || cap == "table.column_width") ? restoredColumn : 0))
                return false;
            return true;
        }

        private static bool ExactFlag(int live, int before)
        {
            // Unknown before (-1) for an owned flag can never verify.
            return before >= 0 && live == before;
        }

        private static bool ExactSizes(List<double> live,
                                       List<double> before,
                                       int onlyIndex = 0)
        {
            if (before == null) return false;
            if (live == null || live.Count != before.Count) return false;
            for (int i = 0; i < before.Count; i++)
            {
                if (onlyIndex >= 1 && i != onlyIndex - 1) continue;
                if (before[i] <= 0) return false;
                if (live[i] <= 0 || !Near(live[i], before[i]))
                    return false;
            }
            return true;
        }

        private static string CellAt(List<string> texts, int columns,
                                     int row, int column)
        {
            int index = row * columns + column;
            return index >= 0 && index < texts.Count ? texts[index] ?? "" : "";
        }

        // ---- created-shape identification ----------------------------------

        /// <summary>The one shape id present after apply that was not
        /// present at preview, or 0 when the diff is not exactly one new
        /// shape (then Reject must not guess which shape to delete).</summary>
        public static int CreatedShapeId(IList<int> beforeIds,
                                         IList<int> afterIds)
        {
            if (beforeIds == null || afterIds == null) return 0;
            var before = new HashSet<int>(beforeIds);
            int found = 0;
            foreach (int id in afterIds)
            {
                if (id == 0 || before.Contains(id)) continue;
                if (found != 0 && found != id) return 0;
                found = id;
            }
            return found;
        }

        // ---- expansion-lane argument validation (pure) --------------------
        // Whitelists and bounds for the capabilities added after the
        // 55-capability audit. The COM layer calls these before the
        // preview is shown (DescribePreview) and again at apply time, so
        // an invalid argument is rejected before the user confirms and
        // can never reach PowerPoint through a stale preview.

        /// <summary>direction argument: rtl | ltr | auto (default auto).</summary>
        public static string DirectionArg(JObject args)
        {
            string direction = ArgString(args, "direction", "auto")
                .Trim().ToLowerInvariant();
            if (direction != "rtl" && direction != "ltr" &&
                direction != "auto")
                throw new ArgumentException(
                    "direction must be rtl, ltr or auto.");
            return direction;
        }

        /// <summary>Resolve rtl/ltr/auto against sample text: Persian /
        /// Arabic-script text is RTL, English LTR; text with no strong
        /// letter defaults to LTR (never guesses RTL).</summary>
        public static string ResolveDirection(string requested,
                                              string sampleText)
        {
            string direction = (requested ?? "auto").Trim()
                .ToLowerInvariant();
            if (direction == "rtl" || direction == "ltr") return direction;
            if (direction != "auto")
                throw new ArgumentException(
                    "direction must be rtl, ltr or auto.");
            bool? rtl = Localization.TextDirection.FirstStrongIsRtl(
                sampleText ?? "");
            return rtl.HasValue && rtl.Value ? "rtl" : "ltr";
        }

        public static string ValidateBoundedName(string name, string what,
                                                 int maxChars)
        {
            string value = (name ?? "").Trim();
            if (value.Length == 0)
                throw new ArgumentException(what + " is required.");
            if (value.Length > maxChars)
                throw new ArgumentException(what + " must be at most " +
                    maxChars + " characters.");
            foreach (char c in value)
                if (char.IsControl(c) || IsBidiSpoof(c))
                    throw new ArgumentException(what +
                        " must not contain control or bidi-override characters.");
            return value;
        }

        /// <summary>Bidi override/isolate controls and BOM: invisible
        /// direction spoofing in a name or text the user approves in a
        /// preview. ZWNJ/ZWJ and LRM/RLM (legitimate Dari/English
        /// mixing) stay legal.</summary>
        public static bool IsBidiSpoof(char c)
        {
            return (c >= '\u202A' && c <= '\u202E') ||
                   (c >= '\u2066' && c <= '\u2069') || c == '\uFEFF' || c == '\u061C';
        }

        /// <summary>Model-supplied document text must stay plain text:
        /// no C0 control characters other than tab/line breaks (field
        /// marks, cell marks and friends are structural in Office, not
        /// text) and no bidi-override spoofing. This is the Word/
        /// PowerPoint analogue of the Excel formula-injection guard:
        /// a text write must not smuggle structure the preview cannot
        /// show. Returns the text unchanged.</summary>
        public static string ValidatePlainText(string text, string what)
        {
            string value = text ?? "";
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsHighSurrogate(c) &&
                    (i + 1 >= value.Length ||
                     !char.IsLowSurrogate(value[i + 1])))
                    throw new ArgumentException(what +
                        " must be plain text (no unpaired surrogates).");
                if (char.IsLowSurrogate(c) &&
                    (i == 0 || !char.IsHighSurrogate(value[i - 1])))
                    throw new ArgumentException(what +
                        " must be plain text (no unpaired surrogates).");
                if (c == '\t' || c == '\r' || c == '\n') continue;
                if (char.IsControl(c) || IsBidiSpoof(c))
                    throw new ArgumentException(what +
                        " must be plain text (no control or " +
                        "bidi-override characters).");
            }
            return value;
        }

        /// <summary>shape.group targets: 2..50 distinct shape names or
        /// one-based indices, returned as trimmed strings.</summary>
        public static string[] ValidateGroupShapes(JObject args)
        {
            var array = args == null ? null : args["shapes"] as JArray;
            if (array == null || array.Count < 2 || array.Count > 50)
                throw new ArgumentException(
                    "shapes must be an array of 2..50 shape names or indices.");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var token in array)
            {
                // A name (string) or one-based index (integer) only:
                // true/1.5/{...}/[...] stringified by ToString would
                // otherwise pass preview as a "name" and fail — or
                // worse, resolve — only at apply time.
                if (token == null ||
                    (token.Type != JTokenType.String &&
                     token.Type != JTokenType.Integer))
                    throw new ArgumentException(
                        "Each shapes entry must be a shape name or index.");
                string entry = Agent.Database.JalaliCalendar
                    .NormalizeDigits(token.ToString().Trim());
                if (entry.Length == 0 || entry.Length > 255)
                    throw new ArgumentException(
                        "Each shapes entry must be a shape name or index (1..255 characters).");
                ValidatePlainText(entry, "shapes entry");
                int index;
                bool isIndex = TryShapeIndex(entry, out index);
                if (isIndex && index < 1)
                    throw new ArgumentException(
                        "Shape indices are one-based.");
                // "۲" and "2" are the same shape: duplicate detection
                // on the raw spelling let both into one group call.
                string seenKey = isIndex
                    ? "#" + index.ToString(
                        System.Globalization.CultureInfo.InvariantCulture)
                    : entry;
                if (!seen.Add(seenKey))
                    throw new ArgumentException(
                        "Duplicate shape in shapes: " + entry);
                result.Add(entry);
            }
            return result.ToArray();
        }

        /// <summary>table.merge_cells rectangle: ordered, at least two
        /// cells, bounded. Returns {startRow,startColumn,endRow,endColumn}.</summary>
        public static int[] ValidateMergeRectangle(JObject args)
        {
            int startRow = BoundedInt(args, "startRow", 1, 1, 75);
            int startColumn = BoundedInt(args, "startColumn", 1, 1, 75);
            int endRow = BoundedInt(args, "endRow", startRow, 1, 75);
            int endColumn = BoundedInt(args, "endColumn", startColumn, 1, 75);
            if (endRow < startRow || endColumn < startColumn)
                throw new ArgumentException(
                    "endRow/endColumn must not precede startRow/startColumn.");
            if (endRow == startRow && endColumn == startColumn)
                throw new ArgumentException(
                    "Merging needs at least two cells.");
            return new[] { startRow, startColumn, endRow, endColumn };
        }

        public static void ValidateBandingArgs(JObject args)
        {
            // Validate EVERY supplied flag, not just the first valid
            // one: {horizontal:true, vertical:"yes"} used to pass
            // preview, then throw at apply after the horizontal flag
            // had already been written (partial apply).
            bool any = false;
            foreach (string key in new[] { "horizontal", "vertical",
                     "firstRow", "lastRow", "firstColumn", "lastColumn" })
                if (args != null && args[key] != null &&
                    args[key].Type != JTokenType.Null)
                {
                    // Validate EVERY supplied flag: returning after the
                    // first let an invalid later flag through preview,
                    // then apply half-applied before throwing.
                    bool value;
                    if (!TryParseBoolArg(args[key].ToString(), out value))
                        throw new ArgumentException(
                            key + " must be true or false.");
                    any = true;
                }
            if (!any)
                throw new ArgumentException(
                    "table.banding needs at least one of horizontal, vertical, firstRow, lastRow, firstColumn, lastColumn.");
        }

        public static void ValidateCropArgs(JObject args)
        {
            bool any = false;
            foreach (string key in new[] { "left", "right", "top", "bottom" })
            {
                if (args == null || args[key] == null ||
                    args[key].Type == JTokenType.Null) continue;
                any = true;
                double value = ArgDouble(args, key, -1);
                if (double.IsNaN(value) || double.IsInfinity(value) ||
                    value < 0 || value > 5000)
                    throw new ArgumentException(key +
                        " crop must be between 0 and 5000 points.");
            }
            if (!any)
                throw new ArgumentException(
                    "picture.crop needs at least one of left, right, top, bottom (points).");
        }

        /// <summary>shape.position preview validation: at least one
        /// finite in-bounds field, exactly apply's bounds. Empty/
        /// zero/NaN geometry used to reach confirmation, then throw
        /// at apply — or succeed as a silent no-op with no journal.</summary>
        public static void ValidateShapePositionArgs(JObject args)
        {
            bool any = false;
            foreach (string key in new[] { "left", "top" })
                if (HasArg(args, key))
                { BoundedDouble(args, key, -5000, 10000); any = true; }
            foreach (string key in new[] { "width", "height" })
                if (HasArg(args, key))
                { BoundedDouble(args, key, 1, 10000); any = true; }
            if (!any)
                throw new ArgumentException(
                    "shape.position needs at least one of left, top, width, height.");
        }

        private static void BoundedDouble(JObject args, string key,
            double min, double max)
        {
            double value;
            if (!HostGuards.TryParseDoubleArg(
                    ArgString(args, key, ""), out value) ||
                double.IsNaN(value) || double.IsInfinity(value) ||
                value < min || value > max)
                throw new ArgumentException(key + " must be between " +
                    min + " and " + max + ".");
        }

        public static void ValidateTextMarginsArgs(JObject args)
        {
            bool any = false;
            foreach (string key in new[] { "left", "right", "top", "bottom" })
                if (HasArg(args, key))
                { BoundedDouble(args, key, 0, 500); any = true; }
            if (!any)
                throw new ArgumentException(
                    "text.margins needs at least one of left, right, top, bottom.");
        }

        /// <summary>Office.XlChartType values for the chart.type
        /// whitelist (same five types chart.insert accepts).</summary>
        public static int ChartTypeValue(string type)
        {
            switch ((type ?? "").Trim().ToLowerInvariant())
            {
                case "column": return 53;  // xlColumnClustered
                case "bar": return 57;     // xlBarClustered
                case "line": return 4;     // xlLine
                case "pie": return 5;      // xlPie
                case "area": return 1;     // xlArea
                default:
                    throw new ArgumentException(
                        "type must be column, bar, line, pie or area.");
            }
        }

        /// <summary>Office.XlLegendPosition values.</summary>
        public static int LegendPositionValue(string position)
        {
            switch ((position ?? "").Trim().ToLowerInvariant())
            {
                case "bottom": return -4107; // xlLegendPositionBottom
                case "top": return -4160;    // xlLegendPositionTop
                case "left": return -4131;   // xlLegendPositionLeft
                case "right": return -4152;  // xlLegendPositionRight
                default:
                    throw new ArgumentException(
                        "position must be bottom, top, left or right.");
            }
        }

        public static string ValidateAnimationEffect(string effect)
        {
            string value = (effect ?? "").Trim().ToLowerInvariant();
            switch (value)
            {
                case "fade": case "appear": case "fly": case "wipe":
                case "blinds": case "checkerboard": case "split":
                case "spin": case "growshrink": case "teeter":
                    return value;
                default:
                    throw new ArgumentException("effect must be fade, " +
                        "appear, fly, wipe, blinds, checkerboard, split, " +
                        "spin, growShrink or teeter.");
            }
        }

        public static string ValidateAnimationTrigger(string trigger)
        {
            string value = (trigger ?? "after").Trim().ToLowerInvariant();
            if (value != "click" && value != "with" && value != "after")
                throw new ArgumentException(
                    "trigger must be click, with or after.");
            return value;
        }

        public static string ValidateTransitionType(string type)
        {
            string value = (type ?? "fade").Trim().ToLowerInvariant();
            switch (value)
            {
                case "none": case "fade": case "push": case "wipe":
                case "split": case "blinds": case "checkerboard":
                case "cover": case "dissolve":
                    return value;
                default:
                    throw new ArgumentException("type must be none, " +
                        "fade, push, wipe, split, blinds, checkerboard, " +
                        "cover or dissolve.");
            }
        }

        /// <summary>AutoShape types shape.add accepts. The original four
        /// (rectangle, ellipse, roundedRectangle, arrow) plus line are
        /// kept; the rest are the common presentation shapes.</summary>
        public static string ValidateAutoShapeType(string type)
        {
            string value = (type ?? "rectangle").Trim().ToLowerInvariant();
            switch (value)
            {
                case "rectangle": case "ellipse": case "line":
                case "roundedrectangle": case "arrow":
                case "triangle": case "diamond": case "pentagon":
                case "hexagon": case "octagon": case "heart":
                case "cloud": case "sun": case "moon": case "chevron":
                case "cube": case "cylinder": case "donut":
                case "parallelogram": case "trapezoid": case "cross":
                case "leftarrow": case "uparrow": case "downarrow":
                    return value;
                default:
                    throw new ArgumentException("type must be rectangle, " +
                        "ellipse, line, roundedRectangle, arrow, triangle, " +
                        "diamond, pentagon, hexagon, octagon, heart, cloud, " +
                        "sun, moon, chevron, cube, cylinder, donut, " +
                        "parallelogram, trapezoid, cross, leftArrow, " +
                        "upArrow or downArrow.");
            }
        }

        /// <summary>Appended speaker-notes text: existing notes keep
        /// their content, the addition starts on a new line unless the
        /// notes are empty or already end with a line break.</summary>
        public static string AppendNotesText(string before, string addition)
        {
            string existing = before ?? "";
            string add = ValidatePlainText(addition ?? "", "text");
            if (add.Trim().Length == 0)
                throw new ArgumentException("text is required.");
            if (existing.Length == 0) return add;
            if (existing.EndsWith("\n") || existing.EndsWith("\r"))
                return existing + add;
            return existing + "\n" + add;
        }

        private static int BoundedInt(JObject args, string key,
                                      int fallback, int min, int max)
        {
            // A supplied-but-invalid value (1.5, "x", true, {...}) must
            // fail preview, never silently fall back: the preview would
            // promise one rectangle and apply would merge another.
            var token = args == null ? null : args[key];
            int value;
            if (token == null || token.Type == JTokenType.Null)
                value = fallback;
            else if (!int.TryParse(
                    Agent.Database.JalaliCalendar.NormalizeDigits(
                        token.ToString().Trim()),
                    NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out value))
                throw new ArgumentException(key +
                    " must be a whole number.");
            if (value < min || value > max)
                throw new ArgumentException(key + " must be between " +
                    min + " and " + max + ".");
            return value;
        }

        // ---- cloning / argument helpers ------------------------------------

        public static JournalPptShapeState CloneShape(JournalPptShapeState s)
        {
            if (s == null) return null;
            return new JournalPptShapeState
            {
                Name = s.Name, Left = s.Left, Top = s.Top,
                Width = s.Width, Height = s.Height, Rotation = s.Rotation,
                Visible = s.Visible, LockAspect = s.LockAspect,
                ShadowVisible = s.ShadowVisible,
                BulletVisible = s.BulletVisible,
                HorizontalFlip = s.HorizontalFlip,
                VerticalFlip = s.VerticalFlip,
                LineVisible = s.LineVisible, FillType = s.FillType,
                FillColorOle = s.FillColorOle, LineColorOle = s.LineColorOle,
                FontColorOle = s.FontColorOle,
                FillTransparency = s.FillTransparency,
                LineWeight = s.LineWeight, FontName = s.FontName,
                FontNameComplexScript = s.FontNameComplexScript,
                FontSize = s.FontSize, Bold = s.Bold, Italic = s.Italic,
                Alignment = s.Alignment, AutoSize = s.AutoSize,
                MarginLeft = s.MarginLeft, MarginRight = s.MarginRight,
                MarginTop = s.MarginTop, MarginBottom = s.MarginBottom,
                ZOrderPosition = s.ZOrderPosition,
                HyperlinkAddress = s.HyperlinkAddress,
                AlternativeText = s.AlternativeText,
                TextDirection = s.TextDirection,
                CropLeft = s.CropLeft, CropRight = s.CropRight,
                CropTop = s.CropTop, CropBottom = s.CropBottom,
                ChartTitle = s.ChartTitle,
                ChartHasTitle = s.ChartHasTitle,
                ChartHasLegend = s.ChartHasLegend,
                ChartDataLabels = s.ChartDataLabels,
                ChartType = s.ChartType,
                ChartLegendPosition = s.ChartLegendPosition
            };
        }

        public static JournalPptSlideState CloneSlide(JournalPptSlideState s)
        {
            if (s == null) return null;
            return new JournalPptSlideState
            {
                LayoutName = s.LayoutName, LayoutIndex = s.LayoutIndex,
                DesignName = s.DesignName,
                FollowMasterBackground = s.FollowMasterBackground,
                FollowMasterGraphics = s.FollowMasterGraphics,
                BackgroundFillType = s.BackgroundFillType,
                BackgroundColorOle = s.BackgroundColorOle,
                Hidden = s.Hidden,
                SlideWidth = s.SlideWidth, SlideHeight = s.SlideHeight,
                FooterVisible = s.FooterVisible,
                FooterText = s.FooterText,
                SlideNumberVisible = s.SlideNumberVisible,
                NotesAlignment = s.NotesAlignment,
                NotesTextDirection = s.NotesTextDirection
            };
        }

        public static JournalPptTableState CloneTable(JournalPptTableState t)
        {
            if (t == null) return null;
            return new JournalPptTableState
            {
                Rows = t.Rows, Columns = t.Columns,
                CellTexts = t.CellTexts == null ? null
                    : new List<string>(t.CellTexts),
                RowHeights = t.RowHeights == null ? null
                    : new List<double>(t.RowHeights),
                ColumnWidths = t.ColumnWidths == null ? null
                    : new List<double>(t.ColumnWidths),
                HorzBanding = t.HorzBanding, VertBanding = t.VertBanding,
                FirstRow = t.FirstRow, LastRow = t.LastRow,
                FirstColumn = t.FirstColumn, LastColumn = t.LastColumn
            };
        }

        // Explicit JSON null is absent, exactly as apply treats it
        // (CapabilityArgs.Has): {"bold":null} used to count as a
        // change here, so the journal guard expected Bold=0 for a
        // field apply never touched and Reject always refused.
        // Journal snapshot args are RAW model JSON, while the executor
        // parses null-stripped args with CapabilityArgs.I/D/B (Persian
        // digits, "2.0" ints, "1"/"0" bools). These parsers must mirror
        // that exactly, or the expected-after guard diverges from what
        // was applied and Reject refuses (or restores the wrong state).
        internal static bool HasArg(JObject args, string key)
        {
            var token = args == null ? null : args[key];
            return token != null && token.Type != JTokenType.Null;
        }

        internal static string ArgString(JObject args, string key, string fallback)
        {
            var token = args == null ? null : args[key];
            return token == null || token.Type == JTokenType.Null
                ? fallback : token.ToString();
        }

        // Expected-after parsing must agree with apply parsing
        // (CapabilityArgs/HostGuards): Persian/Arabic digits, integral
        // floats and 1/0 booleans are accepted at apply, so a plain
        // invariant TryParse here expected a different after-state
        // and the journal guard then always refused Reject.
        internal static bool TryParseBoolArg(string raw, out bool value)
        {
            value = false;
            if (bool.TryParse((raw ?? "").Trim(), out value)) return true;
            string text = HostGuards.NormalizeNumericText(
                (raw ?? "").Trim());
            if (text == "1") { value = true; return true; }
            if (text == "0") { value = false; return true; }
            return false;
        }

        internal static double ArgDouble(JObject args, string key, double fallback)
        {
            var token = args == null ? null : args[key];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            double value;
            return HostGuards.TryParseDoubleArg(token.ToString(), out value)
                ? value : fallback;
        }

        internal static int ArgInt(JObject args, string key, int fallback)
        {
            var token = args == null ? null : args[key];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            int value;
            return HostGuards.TryParseIntArg(token.ToString(), out value)
                ? value : fallback;
        }

        internal static bool ArgBool(JObject args, string key, bool fallback)
        {
            var token = args == null ? null : args[key];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            bool value;
            return TryParseBoolArg(token.ToString(), out value)
                ? value : fallback;
        }
    }
}
