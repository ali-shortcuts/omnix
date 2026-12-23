using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;
using Word = Microsoft.Office.Interop.Word;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Word-lane capabilities beyond the original 69: Afghan official
    /// letter / meeting-minutes templates, fa-RTL/en-LTR direction for the
    /// selection, single-comment review (single tracked-change review lives
    /// once in OfficeCapabilityEngine with the identity-key guard),
    /// even-page header/footer, containing-table delete, custom-style
    /// modify, internal bookmark hyperlink, footnote/endnote delete and
    /// content-control text. Reachable only through
    /// execute_office_capability, so the registry whitelist, preview /
    /// explicit confirmation and document-scope checks apply unchanged.
    /// Pure argument validation and template planning live in
    /// <see cref="WordLane"/> (proven by the test suite); this layer adds
    /// live document-state validation before confirmation, re-checks the
    /// guards at apply time (the document may have changed while the
    /// confirmation was open), reads every result back, and removes its
    /// own partial template on failure. Real-Word behaviour is unproven
    /// until tested on Windows/Office.
    /// </summary>
    public static class OfficeCapabilityWordLane
    {
        public static IEnumerable<OfficeCapabilityDescriptor> Descriptors()
        {
            var x = new List<OfficeCapabilityDescriptor>();
            Add(x, "document.template_letter", "Templates",
                "Append an Afghan official letter (مکتوب رسمی) or English letter at the document end; missing letter number/date/names stay listed placeholders, never invented. Journal-reversible while unchanged.",
                "language=fa|en,organization,letterNumber,date,to,subject,body,from,attachments[]");
            Add(x, "document.template_minutes", "Templates",
                "Append meeting minutes (صورت‌جلسه) or English minutes at the document end; attendees/decisions are never invented. Journal-reversible while unchanged.",
                "language=fa|en,title,date,time,place,attendees[],agenda[],decisions[{text,owner,due}],notes[],chair,recorder");
            Add(x, "selection.direction", "Formatting",
                "Set selected paragraphs to Persian/Dari RTL or English LTR: reading order, start alignment, proofing language and optional font (incl. complex-script font).",
                "language=fa|en|direction=rtl|ltr,alignment=start|justify|center|keep,fontName(optional)");
            // review.accept_one/reject_one are registered ONCE in
            // OfficeCapabilityEngine (competitor lane) with the
            // read_document_map identity-key guard + pane review list;
            // this lane deliberately does not duplicate them.
            Add(x, "comment.delete_one", "Review",
                "Delete one comment by index, guarded by expected author/text. Cannot be journal-reverted.",
                "index,expectedAuthor(optional),expectedText(optional)");
            Add(x, "table.delete", "Tables",
                "Delete the whole table containing the selection. Cannot be journal-reverted.",
                "");
            Add(x, "style.modify", "Styles",
                "Modify an existing custom paragraph style (built-in styles refused).",
                "name,fontName(optional),fontSize(optional),bold(optional),color(optional #RRGGBB),spaceAfter(optional,points)");
            Add(x, "header.even_page", "Headers/Footers",
                "Set even-page header text in the current section (enables different odd/even headers). Preview shows current text; text-only headers are journal-reversible.",
                "text");
            Add(x, "footer.even_page", "Headers/Footers",
                "Set even-page footer text in the current section (enables different odd/even headers). Preview shows current text; text-only footers are journal-reversible.",
                "text");
            Add(x, "hyperlink.bookmark", "Links",
                "Link the current selection to a bookmark inside this document (no external URL).",
                "bookmark");
            Add(x, "footnote.delete", "References",
                "Delete the first footnote in the current selection. Cannot be journal-reverted.",
                "");
            Add(x, "endnote.delete", "References",
                "Delete the first endnote in the current selection. Cannot be journal-reverted.",
                "");
            Add(x, "content_control.set_text", "Content Controls",
                "Set the text of the one content control matching a title/tag (ambiguous matches refused).",
                "titleOrTag,text");
            return x;
        }

        private static void Add(List<OfficeCapabilityDescriptor> list,
            string id, string category, string description, string args)
        {
            list.Add(new OfficeCapabilityDescriptor
            {
                Host = HostType.Word, Id = id, Category = category,
                Description = description, Arguments = args
            });
        }

        /// <summary>Pre-confirmation live-state validation + concrete
        /// preview. Returns null for capabilities owned elsewhere; throws
        /// before confirmation when the target does not exist or a guard
        /// already mismatches, so the user never approves a blind write.</summary>
        public static string DescribePreview(Word.Application app,
            Word.Document doc, string id, JObject a)
        {
            if (!WordLane.IsLaneCapability(id)) return null;
            string preview = WordLane.PreviewText(id, a);
            var sel = app.Selection;
            switch (id)
            {
                case "document.template_letter":
                case "document.template_minutes":
                    RequireWritable(doc);
                    RequireAppendable(doc);
                    preview += "\nDocument: " + doc.Name + " (" +
                        doc.Paragraphs.Count + " paragraphs; template is " +
                        "appended, existing content is kept).";
                    if (doc.TrackRevisions || doc.Revisions.Count > 0)
                        preview += " Track Changes/revisions are present: " +
                            "the template becomes tracked revisions and " +
                            "Journal Reject is unavailable until they are " +
                            "resolved.";
                    return preview;
                case "selection.direction":
                    RequireWritable(doc);
                    if (sel.Paragraphs.Count > WordLane.MaxDirectionParagraphs)
                        throw new ArgumentException(
                            "Selection spans more than " +
                            WordLane.MaxDirectionParagraphs +
                            " paragraphs; select a smaller range.");
                    return preview + "\nSelection: chars " + sel.Start +
                        "-" + sel.End + ", " + sel.Paragraphs.Count +
                        " paragraph(s) in " + doc.Name + ".";
                case "comment.delete_one":
                {
                    int index = WordLane.GuardIndex(a, "index");
                    if (index > doc.Comments.Count)
                        throw new ArgumentException("index exceeds the " +
                            doc.Comments.Count + " comment(s) in this document.");
                    var comment = doc.Comments[index];
                    string text = BoundedText(comment.Range, 400);
                    WordLane.CheckCommentGuard(a, comment.Author, text);
                    return preview + "\nComment by " + comment.Author +
                        ": \"" + WordReview.OneLine(text, 300) + "\"";
                }
                case "table.delete":
                {
                    var table = ContainingTable(sel);
                    return preview + "\nTable: " + table.Rows.Count +
                        " rows x " + table.Columns.Count + " columns in " +
                        doc.Name + "; first cell: \"" +
                        WordReview.OneLine(
                            BoundedText(table.Cell(1, 1).Range, 200), 200) +
                        "\"";
                }
                case "style.modify":
                {
                    var style = RequireCustomParagraphStyle(doc,
                        CapabilityArgs.S(a, "name", ""));
                    return preview + "\nCurrent: font=" + style.Font.Name +
                        ", size=" + style.Font.Size + ", bold=" +
                        (style.Font.Bold != 0) + ".";
                }
                case "hyperlink.bookmark":
                {
                    string bookmark = WordLane.ValidateBookmarkName(
                        CapabilityArgs.S(a, "bookmark", ""));
                    if (!doc.Bookmarks.Exists(bookmark))
                        throw new ArgumentException(
                            "Bookmark '" + bookmark + "' does not exist.");
                    if (sel.End <= sel.Start)
                        throw new ArgumentException(
                            "Select the text to link first.");
                    return preview + "\nSelected text: \"" +
                        WordReview.OneLine(BoundedText(sel.Range, 300), 300) +
                        "\"";
                }
                case "footnote.delete":
                case "endnote.delete":
                {
                    bool footnote = id == "footnote.delete";
                    int count = footnote
                        ? sel.Range.Footnotes.Count
                        : sel.Range.Endnotes.Count;
                    if (count < 1)
                        throw new InvalidOperationException(
                            "The selection contains no " +
                            (footnote ? "footnote" : "endnote") + ".");
                    var range = footnote
                        ? sel.Range.Footnotes[1].Range
                        : sel.Range.Endnotes[1].Range;
                    return preview + "\nText: \"" +
                        WordReview.OneLine(BoundedText(range, 300), 300) + "\"";
                }
                case "content_control.set_text":
                {
                    var control = RequireSingleContentControl(doc,
                        CapabilityArgs.S(a, "titleOrTag", ""));
                    return preview + "\nCurrent text: \"" +
                        WordReview.OneLine(
                            BoundedText(control.Range, 300), 300) + "\"";
                }
                default:
                    // header.even_page / footer.even_page preview through
                    // the shared header/footer review preview.
                    return preview;
            }
        }

        public static bool TryApplyWord(Word.Application app, string id,
            JObject a)
        {
            if (!WordLane.IsLaneCapability(id)) return false;
            var doc = CapabilityArgs.ActiveWordDocument(app);
            if (doc == null)
                throw new InvalidOperationException("No active Word document.");
            var sel = app.Selection;
            // Re-validate arguments at apply time, not only at preview.
            WordLane.PreviewText(id, a);
            switch (id)
            {
                case "document.template_letter":
                case "document.template_minutes":
                    ApplyTemplate(doc, WordLane.PlanTemplate(id, a));
                    return true;
                case "selection.direction":
                    ApplyDirection(sel, WordLane.PlanDirection(a));
                    return true;
                case "comment.delete_one":
                {
                    int index = WordLane.GuardIndex(a, "index");
                    if (index > doc.Comments.Count)
                        throw new ArgumentException(
                            "That comment no longer exists.");
                    var comment = doc.Comments[index];
                    WordLane.CheckCommentGuard(a, comment.Author,
                        BoundedText(comment.Range, 400));
                    int before = doc.Comments.Count;
                    comment.Delete();
                    if (doc.Comments.Count != before - 1)
                        throw new InvalidOperationException(
                            "Comment delete read-back verification failed.");
                    return true;
                }
                case "table.delete":
                {
                    var table = ContainingTable(sel);
                    int before = doc.Tables.Count;
                    table.Delete();
                    if (doc.Tables.Count != before - 1)
                        throw new InvalidOperationException(
                            "Table delete read-back verification failed.");
                    return true;
                }
                case "style.modify":
                    ApplyStyleModify(doc, a);
                    return true;
                case "header.even_page":
                case "footer.even_page":
                {
                    var section = sel.Sections[1];
                    var setup = section.PageSetup;
                    var target = id == "header.even_page"
                        ? section.Headers[Word.WdHeaderFooterIndex.wdHeaderFooterEvenPages]
                        : section.Footers[Word.WdHeaderFooterIndex.wdHeaderFooterEvenPages];
                    // CleanField is what the preview showed (trimmed,
                    // control/bidi-free); apply exactly that text.
                    string text = WordLane.CleanField(
                        CapabilityArgs.S(a, "text", ""), "text", 2000,
                        false);
                    OMNIX.Core.Logging.PageSetupGuard.Execute(
                        "execute_office_capability", "page_setup",
                        "section1", "unknown", id, true, new[]
                        {
                            new OMNIX.Core.Logging.PageSetupSpec(
                                "OddAndEvenPagesHeaderFooter",
                                OMNIX.Core.Logging.PageSetupValue.Int, -1,
                                () => setup.OddAndEvenPagesHeaderFooter,
                                v => setup.OddAndEvenPagesHeaderFooter =
                                    Convert.ToInt32(v)),
                            new OMNIX.Core.Logging.PageSetupSpec(
                                id == "header.even_page"
                                    ? "EvenPageHeaderText"
                                    : "EvenPageFooterText",
                                OMNIX.Core.Logging.PageSetupValue.Text,
                                text,
                                () => target.Range.Text,
                                v => target.Range.Text =
                                    Convert.ToString(v))
                        });
                    string landed = WordReviewCom.TrimStoryText(
                        target.Range.Text ?? "");
                    if (!string.Equals(landed,
                            WordReviewCom.TrimStoryText(text),
                            StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Even-page header/footer read-back " +
                            "verification failed.");
                    return true;
                }
                case "hyperlink.bookmark":
                {
                    string bookmark = WordLane.ValidateBookmarkName(
                        CapabilityArgs.S(a, "bookmark", ""));
                    if (!doc.Bookmarks.Exists(bookmark))
                        throw new ArgumentException(
                            "Bookmark '" + bookmark + "' does not exist.");
                    if (sel.End <= sel.Start)
                        throw new ArgumentException(
                            "Select the text to link first.");
                    doc.Hyperlinks.Add(sel.Range, "", bookmark,
                        Type.Missing, Type.Missing);
                    // Verify the link target, not a count increase:
                    // re-linking an already-linked selection replaces
                    // the hyperlink (count unchanged) and must not
                    // false-fail, and a count increase alone would not
                    // prove it points at this bookmark.
                    bool landed = false;
                    foreach (Word.Hyperlink link in
                             sel.Range.Hyperlinks)
                    {
                        string sub = null;
                        try { sub = link.SubAddress; } catch { }
                        if (string.Equals(sub, bookmark,
                                StringComparison.OrdinalIgnoreCase))
                        { landed = true; break; }
                    }
                    if (!landed)
                        throw new InvalidOperationException(
                            "Bookmark hyperlink read-back verification failed.");
                    return true;
                }
                case "footnote.delete":
                case "endnote.delete":
                {
                    bool footnote = id == "footnote.delete";
                    int inSelection = footnote
                        ? sel.Range.Footnotes.Count
                        : sel.Range.Endnotes.Count;
                    if (inSelection < 1)
                        throw new InvalidOperationException(
                            "The selection contains no " +
                            (footnote ? "footnote" : "endnote") + ".");
                    int before = footnote
                        ? doc.Footnotes.Count : doc.Endnotes.Count;
                    if (footnote) sel.Range.Footnotes[1].Delete();
                    else sel.Range.Endnotes[1].Delete();
                    int after = footnote
                        ? doc.Footnotes.Count : doc.Endnotes.Count;
                    if (after != before - 1)
                        throw new InvalidOperationException(
                            "Footnote/endnote delete read-back " +
                            "verification failed.");
                    return true;
                }
                case "content_control.set_text":
                {
                    var control = RequireSingleContentControl(doc,
                        CapabilityArgs.S(a, "titleOrTag", ""));
                    string text = WordLane.CleanField(
                        CapabilityArgs.S(a, "text", ""), "text", 4000,
                        false);
                    control.Range.Text = text;
                    string landed = (control.Range.Text ?? "")
                        .TrimEnd('\r', '\a');
                    if (!string.Equals(landed, text.TrimEnd('\r', '\a'),
                            StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Content-control text read-back " +
                            "verification failed.");
                    return true;
                }
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------ parts
        private static void RequireWritable(Word.Document doc)
        {
            if (doc.ReadOnly ||
                doc.ProtectionType != Word.WdProtectionType.wdNoProtection)
                throw new InvalidOperationException(
                    "The active Word document is read-only or protected.");
        }

        private static void RequireAppendable(Word.Document doc)
        {
            int count = doc.Paragraphs.Count;
            if (count >= 1 && doc.Paragraphs[count].Range.Tables.Count > 0)
                throw new InvalidOperationException(
                    "The document ends inside a table; establish a separate " +
                    "body paragraph before appending a template.");
        }

        private static Word.Table ContainingTable(Word.Selection sel)
        {
            if (sel.Tables.Count < 1)
                throw new InvalidOperationException(
                    "Selection is not inside a table.");
            return sel.Tables[1];
        }

        private static string BoundedText(Word.Range range, int maxChars)
        {
            if (range == null) return "";
            var bounded = range.Duplicate;
            if (bounded.End > bounded.Start + maxChars)
                bounded.End = bounded.Start + maxChars;
            return bounded.Text ?? "";
        }


        private static Word.Style RequireCustomParagraphStyle(
            Word.Document doc, string name)
        {
            string wanted = (name ?? "").Trim();
            foreach (Word.Style style in doc.Styles)
            {
                if (!string.Equals(style.NameLocal, wanted,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                if (style.BuiltIn)
                    throw new InvalidOperationException(
                        "Style '" + wanted + "' is built in; OMNIX refuses " +
                        "to modify built-in styles (document-wide blast " +
                        "radius). Create a custom style instead.");
                if (style.Type != Word.WdStyleType.wdStyleTypeParagraph)
                    throw new InvalidOperationException(
                        "Style '" + wanted + "' is not a paragraph style.");
                return style;
            }
            throw new ArgumentException(
                "Style '" + wanted + "' does not exist.");
        }

        private static void ApplyStyleModify(Word.Document doc, JObject a)
        {
            WordLane.ValidateStyleChanges(a);
            var style = RequireCustomParagraphStyle(doc,
                CapabilityArgs.S(a, "name", ""));
            string font = CapabilityArgs.S(a, "fontName", "").Trim();
            if (font.Length > 0)
            {
                style.Font.Name = font;
                try { style.Font.NameBi = font; } catch { }
            }
            if (CapabilityArgs.Has(a, "fontSize"))
                style.Font.Size =
                    (float)CapabilityArgs.D(a, "fontSize", 11, 6, 96);
            if (CapabilityArgs.Has(a, "bold"))
                style.Font.Bold = CapabilityArgs.B(a, "bold") ? -1 : 0;
            // ValidateStyleChanges trims; apply must use the same
            // normalized value or a padded color partially applies
            // (font set) and then throws in ColorOle.
            string color = CapabilityArgs.S(a, "color", "").Trim();
            if (color.Length > 0)
                style.Font.Color =
                    (Word.WdColor)CapabilityArgs.ColorOle(color);
            if (CapabilityArgs.Has(a, "spaceAfter"))
                style.ParagraphFormat.SpaceAfter =
                    (float)CapabilityArgs.D(a, "spaceAfter", 6, 0, 500);
            // Read back the values Word actually stored.
            if (font.Length > 0 && !string.Equals(style.Font.Name, font,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Style font read-back verification failed.");
            if (CapabilityArgs.Has(a, "fontSize") &&
                Math.Abs(style.Font.Size -
                    CapabilityArgs.D(a, "fontSize", 11, 6, 96)) > 0.01)
                throw new InvalidOperationException(
                    "Style size read-back verification failed.");
            if (CapabilityArgs.Has(a, "bold") &&
                (style.Font.Bold != 0) != CapabilityArgs.B(a, "bold"))
                throw new InvalidOperationException(
                    "Style bold read-back verification failed.");
            if (color.Length > 0 &&
                style.Font.Color !=
                    (Word.WdColor)CapabilityArgs.ColorOle(color))
                throw new InvalidOperationException(
                    "Style color read-back verification failed.");
            if (CapabilityArgs.Has(a, "spaceAfter") &&
                Math.Abs(style.ParagraphFormat.SpaceAfter -
                    CapabilityArgs.D(a, "spaceAfter", 6, 0, 500)) > 0.01)
                throw new InvalidOperationException(
                    "Style space-after read-back verification failed.");
        }

        private static Word.ContentControl RequireSingleContentControl(
            Word.Document doc, string titleOrTag)
        {
            string key = (titleOrTag ?? "").Trim();
            Word.ContentControl found = null;
            foreach (Word.ContentControl control in doc.ContentControls)
            {
                if (!string.Equals(control.Title, key,
                        StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(control.Tag, key,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                if (found != null)
                    throw new InvalidOperationException(
                        "More than one content control matches '" + key +
                        "'; refusing an ambiguous write.");
                found = control;
            }
            if (found == null)
                throw new InvalidOperationException(
                    "Content control '" + key + "' not found.");
            if (found.Type != Word.WdContentControlType.wdContentControlText &&
                found.Type != Word.WdContentControlType.wdContentControlRichText &&
                found.Type != Word.WdContentControlType.wdContentControlComboBox &&
                found.Type != Word.WdContentControlType.wdContentControlDropdownList)
                throw new InvalidOperationException(
                    "Content control '" + key + "' is not a text control.");
            return found;
        }

        private static void ApplyDirection(Word.Selection sel,
            WordDirectionPlan plan)
        {
            if (sel.Paragraphs.Count > WordLane.MaxDirectionParagraphs)
                throw new ArgumentException(
                    "Selection spans too many paragraphs.");
            var format = sel.ParagraphFormat;
            format.ReadingOrder = plan.Persian
                ? Word.WdReadingOrder.wdReadingOrderRtl
                : Word.WdReadingOrder.wdReadingOrderLtr;
            if (plan.Alignment == "start")
                format.Alignment = plan.Persian
                    ? Word.WdParagraphAlignment.wdAlignParagraphRight
                    : Word.WdParagraphAlignment.wdAlignParagraphLeft;
            else if (plan.Alignment == "justify")
                format.Alignment =
                    Word.WdParagraphAlignment.wdAlignParagraphJustify;
            else if (plan.Alignment == "center")
                format.Alignment =
                    Word.WdParagraphAlignment.wdAlignParagraphCenter;
            sel.Range.LanguageID = (Word.WdLanguageID)plan.LanguageId;
            if (plan.FontName != null)
            {
                sel.Font.Name = plan.FontName;
                // Complex-script font: without NameBi, Dari text keeps the
                // old font even though Font.Name changed.
                try { sel.Font.NameBi = plan.FontName; } catch { }
            }
            var expected = plan.Persian
                ? Word.WdReadingOrder.wdReadingOrderRtl
                : Word.WdReadingOrder.wdReadingOrderLtr;
            // Every selected paragraph, not just the first: a
            // selection spanning table cells/sections can land the
            // direction on paragraph 1 and miss the rest.
            for (int i = 1; i <= sel.Paragraphs.Count; i++)
                if (sel.Paragraphs[i].Format.ReadingOrder != expected)
                    throw new InvalidOperationException(
                        "Direction read-back verification failed; inspect " +
                        "the selected paragraphs before retrying.");
        }

        private static void ApplyTemplate(Word.Document doc,
            WordTemplatePlan plan)
        {
            RequireWritable(doc);
            RequireAppendable(doc);
            bool blank = doc.Content.End - doc.Content.Start <= 1 &&
                doc.Tables.Count == 0 && doc.Shapes.Count == 0 &&
                doc.InlineShapes.Count == 0;
            int paragraphsBefore = doc.Paragraphs.Count;
            int firstIndex = blank ? 1 : paragraphsBefore + 1;
            int cleanupStart = blank ? 0 : doc.Content.End;
            try
            {
                for (int i = 0; i < plan.Paragraphs.Count; i++)
                {
                    var item = plan.Paragraphs[i];
                    Word.Paragraph paragraph;
                    if (blank && i == 0) paragraph = doc.Paragraphs[1];
                    else
                    {
                        object missing = Type.Missing;
                        paragraph = doc.Paragraphs.Add(ref missing);
                    }
                    var range = paragraph.Range.Duplicate;
                    if (range.End > range.Start) range.End = range.End - 1;
                    range.Text = item.Text;
                    paragraph = doc.Paragraphs[firstIndex + i];
                    range = paragraph.Range;
                    range.set_Style((object)WordParagraphWriter.StyleId(
                        item.Role));
                    var design = Agent.Database.DesignSystem.Word.PlanFor(
                        item.Role, plan.Persian);
                    range.Font.Size = design.FontSize;
                    range.Font.Bold = design.Bold || item.Bold ? -1 : 0;
                    range.Font.Name = design.FontName;
                    try { range.Font.NameBi = design.FontName; } catch { }
                    range.Font.Color = (Word.WdColor)
                        Agent.Database.DesignSystem.OleColor(
                            design.FontColor);
                    paragraph.Format.ReadingOrder = plan.Persian
                        ? Word.WdReadingOrder.wdReadingOrderRtl
                        : Word.WdReadingOrder.wdReadingOrderLtr;
                    paragraph.Format.Alignment =
                        design.Alignment == "center"
                            ? Word.WdParagraphAlignment.wdAlignParagraphCenter
                            : design.Alignment == "right"
                                ? Word.WdParagraphAlignment.wdAlignParagraphRight
                                : Word.WdParagraphAlignment.wdAlignParagraphLeft;
                    paragraph.Format.SpaceAfter =
                        (float)design.SpaceAfterPt;
                    string landed = (doc.Paragraphs[firstIndex + i]
                        .Range.Text ?? "").TrimEnd('\r', '\a');
                    if (!string.Equals(landed, item.Text,
                            StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            "Template paragraph read-back verification " +
                            "failed at paragraph " + (firstIndex + i) + ".");
                }
                try { doc.Paragraphs[firstIndex].Range.Select(); }
                catch { }
            }
            catch
            {
                // Remove only the partial template this call appended; the
                // pre-existing document (and its final paragraph mark)
                // stays untouched.
                try
                {
                    int end = Math.Max(cleanupStart, doc.Content.End - 1);
                    if (end > cleanupStart)
                        doc.Range(cleanupStart, end).Delete();
                    if (blank && doc.Paragraphs.Count >= 1)
                    {
                        var first = doc.Paragraphs[1].Range.Duplicate;
                        if (first.End > first.Start)
                            first.End = first.End - 1;
                        first.Text = "";
                    }
                }
                catch { }
                throw;
            }
        }
    }
}
