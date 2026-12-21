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

        /// <summary>Make a master/layout/design name safe for the
        /// semicolon-delimited document map the model reads.</summary>
        public static string MapSafe(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string clean = value.Replace(';', ',').Replace('\r', ' ')
                .Replace('\n', ' ').Trim();
            if (maxChars > 0 && clean.Length > maxChars)
                clean = clean.Substring(0, maxChars);
            return clean;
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
                    return SnapshotNeed.ShapeState;
                case "table.add_row":
                case "table.add_column":
                case "table.delete_row":
                case "table.delete_column":
                    return SnapshotNeed.TableState;
                case "slide.background":
                case "slide.follow_master_background":
                case "slide.layout":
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
                    if (args["left"] != null) fields.Add("Left");
                    if (args["top"] != null) fields.Add("Top");
                    if (args["width"] != null) fields.Add("Width");
                    if (args["height"] != null) fields.Add("Height");
                    break;
                case "shape.align":
                    // Aligning against the slide moves one axis only.
                    string alignment = ArgString(args, "alignment", "left")
                        .ToLowerInvariant();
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
                    if (args["fontSize"] != null) fields.Add("FontSize");
                    if (args["bold"] != null) fields.Add("Bold");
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
                        fields.Add("FontName");
                    if (args["size"] != null) fields.Add("FontSize");
                    if (args["bold"] != null) fields.Add("Bold");
                    if (args["italic"] != null) fields.Add("Italic");
                    if (ArgString(args, "color", "").Length > 0)
                        fields.Add("FontColorOle");
                    break;
                case "text.paragraph": fields.Add("Alignment"); break;
                case "text.bullets": fields.Add("BulletVisible"); break;
                case "text.autofit": fields.Add("AutoSize"); break;
                case "text.margins":
                    fields.Add("MarginLeft"); fields.Add("MarginRight");
                    fields.Add("MarginTop"); fields.Add("MarginBottom");
                    break;
                case "hyperlink.add": fields.Add("HyperlinkAddress"); break;
                case "table.cell_format":
                    if (ArgString(args, "fillColor", "").Length > 0)
                    { fields.Add("FillType"); fields.Add("FillColorOle"); }
                    if (ArgString(args, "fontColor", "").Length > 0)
                        fields.Add("FontColorOle");
                    if (args["fontSize"] != null) fields.Add("FontSize");
                    if (args["bold"] != null) fields.Add("Bold");
                    break;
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
                    fields.Add("LayoutName"); fields.Add("LayoutIndex");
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
                    if (args["left"] != null) after.Left = ArgDouble(args, "left", after.Left);
                    if (args["top"] != null) after.Top = ArgDouble(args, "top", after.Top);
                    if (args["width"] != null) after.Width = ArgDouble(args, "width", after.Width);
                    if (args["height"] != null) after.Height = ArgDouble(args, "height", after.Height);
                    break;
                case "shape.format":
                    if (ArgString(args, "fillColor", "").Length > 0)
                        after.FillColorOle = ArgString(args, "fillColor", "");
                    if (ArgString(args, "lineColor", "").Length > 0)
                        after.LineColorOle = ArgString(args, "lineColor", "");
                    if (ArgString(args, "fontColor", "").Length > 0)
                        after.FontColorOle = ArgString(args, "fontColor", "");
                    if (args["fontSize"] != null)
                        after.FontSize = ClampFontSize(ArgDouble(args, "fontSize", 18));
                    if (args["bold"] != null)
                        after.Bold = ArgBool(args, "bold", false) ? 1 : 0;
                    break;
                case "shape.rename":
                    after.Name = ArgString(args, "name", "Shape");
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
                        after.FontName = ArgString(args, "name", "");
                    if (args["size"] != null)
                        after.FontSize = ArgDouble(args, "size", 18);
                    if (args["bold"] != null)
                        after.Bold = ArgBool(args, "bold", false) ? 1 : 0;
                    if (args["italic"] != null)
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
                    after.MarginLeft = ArgDouble(args, "left", 7.2);
                    after.MarginRight = ArgDouble(args, "right", 7.2);
                    after.MarginTop = ArgDouble(args, "top", 3.6);
                    after.MarginBottom = ArgDouble(args, "bottom", 3.6);
                    break;
                case "hyperlink.add":
                    after.HyperlinkAddress = ArgString(args, "url", "");
                    break;
                case "table.cell_format":
                    if (ArgString(args, "fillColor", "").Length > 0)
                        after.FillColorOle = ArgString(args, "fillColor", "");
                    if (ArgString(args, "fontColor", "").Length > 0)
                        after.FontColorOle = ArgString(args, "fontColor", "");
                    if (args["fontSize"] != null)
                        after.FontSize = ArgDouble(args, "fontSize", 14);
                    if (args["bold"] != null)
                        after.Bold = ArgBool(args, "bold", false) ? 1 : 0;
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
        /// after-state on every changed field. For align/zorder the exact
        /// landing value is PowerPoint's, so the guard is weaker but still
        /// honest: the field must differ from before (the change landed)
        /// — restoring the before value then cannot erase a state OMNIX
        /// did not create. Unknown (-1/null) captured values never match:
        /// a guard we cannot verify must refuse, not guess.</summary>
        public static bool GuardMatchesShape(JournalPptShapeState live,
            JournalPptShapeState before, JournalPptShapeState expectedAfter,
            IList<string> changedFields, string capability)
        {
            if (live == null || before == null || expectedAfter == null ||
                changedFields == null || changedFields.Count == 0)
                return false;
            string cap = (capability ?? "").Trim().ToLowerInvariant();
            foreach (string field in changedFields)
            {
                if (cap == "shape.align" || cap == "shape.zorder")
                {
                    if (ShapeFieldEquals(live, before, field)) return false;
                    continue;
                }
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
                case "FillColorOle": return TextEquals(a.FillColorOle, b.FillColorOle);
                case "LineColorOle": return TextEquals(a.LineColorOle, b.LineColorOle);
                case "FontColorOle": return TextEquals(a.FontColorOle, b.FontColorOle);
                case "FillTransparency":
                    return a.FillTransparency >= 0 && Near(a.FillTransparency, b.FillTransparency);
                case "LineWeight":
                    return a.LineWeight >= 0 && Near(a.LineWeight, b.LineWeight);
                case "FontName": return TextEquals(a.FontName, b.FontName);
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
                        if (!TextEquals(live.BackgroundColorOle,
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
                default:
                    return null;
            }
            return new JournalPptTableState
            {
                Rows = rows,
                Columns = cols,
                CellTexts = texts,
                RowHeights = null,
                ColumnWidths = null
            };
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
                if (!string.Equals(live.CellTexts[i] ?? "",
                        expectedAfter.CellTexts[i] ?? "",
                        StringComparison.Ordinal))
                    return false;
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
                FontSize = s.FontSize, Bold = s.Bold, Italic = s.Italic,
                Alignment = s.Alignment, AutoSize = s.AutoSize,
                MarginLeft = s.MarginLeft, MarginRight = s.MarginRight,
                MarginTop = s.MarginTop, MarginBottom = s.MarginBottom,
                ZOrderPosition = s.ZOrderPosition,
                HyperlinkAddress = s.HyperlinkAddress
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
                SlideWidth = s.SlideWidth, SlideHeight = s.SlideHeight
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
                    : new List<double>(t.ColumnWidths)
            };
        }

        internal static string ArgString(JObject args, string key, string fallback)
        {
            var token = args == null ? null : args[key];
            return token == null ? fallback : token.ToString();
        }

        internal static double ArgDouble(JObject args, string key, double fallback)
        {
            double value;
            return double.TryParse(ArgString(args, key, ""),
                NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                ? value : fallback;
        }

        internal static int ArgInt(JObject args, string key, int fallback)
        {
            int value;
            return int.TryParse(ArgString(args, key, ""), out value)
                ? value : fallback;
        }

        internal static bool ArgBool(JObject args, string key, bool fallback)
        {
            bool value;
            return bool.TryParse(ArgString(args, key, ""), out value)
                ? value : fallback;
        }
    }
}
