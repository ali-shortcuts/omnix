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
        // Comment pin text from the live comment (body +
        // anchor scope + initials + date); shared by preview
        // pinning and the apply guard so they cannot disagree.
        internal static string CommentPinTextOf(
            Word.Comment comment)
        {
            int start = -1, end = -1, story = -1;
            try
            {
                var scope = comment.Scope;
                start = scope.Start;
                end = scope.End;
                story = (int)scope.StoryType;
            }
            catch { }
            string initials = "";
            try { initials = comment.Initial ?? ""; }
            catch { }
            string date = "";
            try
            {
                date = comment.Date.ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    System.Globalization.CultureInfo
                        .InvariantCulture);
            }
            catch { }
            return WordLane.CommentPinText(
                comment.Range.Text ?? "", start, end, story,
                initials, date);
        }

        public static IEnumerable<OfficeCapabilityDescriptor> Descriptors()
        {
            var x = new List<OfficeCapabilityDescriptor>();
            Add(x, "document.template_letter", "Templates",
                "Append an Afghan official letter (مکتوب رسمی) or English letter at the document end; missing letter number/date/names stay listed placeholders, never invented. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,letterNumber,date,to,subject,body,from,attachments[]");
            Add(x, "document.template_minutes", "Templates",
                "Append meeting minutes (صورت‌جلسه) or English minutes at the document end; attendees/decisions are never invented. Journal-reversible while unchanged.",
                "language=fa|en (default fa),title(optional, default صورت‌جلسه/Meeting minutes),date,time,place,attendees[],agenda[],decisions[{text,owner,due}],notes[],chair,recorder");
            Add(x, "document.template_cv", "Templates",
                "Append a Dari خلص سوانح / English CV at the document end from the user's real details only; missing name/contact stay listed placeholders, experience/education are never invented. Journal-reversible while unchanged.",
                "language=fa|en (default fa),name,profession,phone,email,city,summary,experience[{role,organization,dates,details}],education[{degree,school,dates,details}],skills[],languages[]");
            Add(x, "document.template_inquiry", "Templates",
                "Append an Afghan official inquiry (استعلام, incl. استعلام قیمت / price inquiry) or English inquiry at the document end; questions, items and the reply deadline are never invented, missing number/date/deadline stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,letterNumber,date,to,subject,body,questions[],items[{name,quantity,specification}],replyBy,from,attachments[]");
            Add(x, "document.template_proposal", "Templates",
                "Append an Afghan official proposal (پیشنهاد seeking منظوری) or English proposal at the document end; the proposal and any amount come only from the user, missing مقام/منظوری stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,letterNumber,date,to,subject,background,proposal,justification,cost,from,attachments[]");
            Add(x, "document.template_certificate", "Templates",
                "Append a تقدیرنامه / تصدیق‌نامه (certificate of appreciation) or English certificate at the document end; the achievement comes only from the user, missing نمبر/تاریخ/گیرنده stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,certificateNumber,date,recipient,title(optional, default تقدیرنامه),achievement,from,attachments[]");
            Add(x, "document.template_contract", "Templates",
                "Append a قرارداد / توافق‌نامه (contract) or English contract draft at the document end; parties, amount and clauses come only from the user, missing parties/dates/witnesses stay listed placeholders; a draft for review, not legal advice. Journal-reversible while unchanged.",
                "language=fa|en (default fa),title(optional, default قرارداد),contractNumber,date,place,partyOne,partyTwo,subject,amount,duration,startDate,endDate,terms[],witnesses[]");
            Add(x, "document.template_petition", "Templates",
                "Append an عریضه (formal petition to an authority) or English petition at the document end; subject plus شرح/درخواست come only from the user, missing petitioner/phone/اجراات stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),to,subject,body,request,petitioner,fatherName,residence,phone,date,attachments[]");
            Add(x, "document.template_introduction", "Templates",
                "Append a معرفی‌نامه (introduction/referral letter) or English introduction letter at the document end; the person and purpose come only from the user, missing نمبر/اعتبار stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,letterNumber,date,to,person,role,purpose,validFrom,validUntil,from,attachments[]");
            Add(x, "document.template_leave", "Templates",
                "Append a درخواست رخصتی (leave request) or English leave request at the document end; the دلیل comes only from the user, مدت never longer than the date span, missing کارمند/نوع رخصتی/منظوری stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,to,employee,role,leaveType,startDate,endDate,days,reason,substitute,phone,date,attachments[]");
            Add(x, "document.template_invitation", "Templates",
                "Append a دعوت‌نامه (invitation) or English invitation at the document end; the محفل comes only from the user, مهلت تأیید حضور never after the event date, missing مهمان/تاریخ/ساعت/مکان/تماس stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),host,guest,event,body,date,time,venue,rsvpBy,phone,from");
            Add(x, "document.template_notice", "Templates",
                "Append an اطلاعیه / اعلان (official notice) or English notice at the document end; title and متن come only from the user, مهلت/تطبیق never before the نشر date, missing نمبر/مخاطبین/مهلت/تماس stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,noticeNumber,date,title,audience,body,effectiveDate,deadline,phone,from,attachments[]");
            Add(x, "document.template_resignation", "Templates",
                "Append an استعفانامه (resignation letter) or English resignation at the document end; the دلیل comes only from the user, آخرین روز کاری never before the نامه date, missing کارمند/وظیفه/منظوری stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,to,employee,role,reason,body,date,effectiveDate,handover,phone,attachments[]");
            Add(x, "document.template_job_application", "Templates",
                "Append a درخواست وظیفه / عریضه استخدام (job application / cover letter) or English application at the document end; the بست comes only from the user, مهلت تسلیم never before the نامه date, missing درخواست‌دهنده/تحصیلات/مهلت/ضمایم stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,to,position,applicant,fatherName,education,body,phone,email,date,deadline,attachments[]");
            Add(x, "document.template_commitment", "Templates",
                "Append a تعهدنامه (commitment letter / undertaking) or English commitment at the document end; the commitments come only from the user and no penalty clause is invented, ختم اعتبار never before the نامه date, missing تعهددهنده/موضوع/اعتبار/شاهدان stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,person,fatherName,role,subject,commitments[],body,date,validUntil,consequence,witnesses[],phone,attachments[]");
            Add(x, "document.template_receipt", "Templates",
                "Append a رسید پول (money receipt) or English receipt at the document end; the amount, currency (AFN افغانی / USD دالر) and بابت come only from the user, مبلغ به عدد و حروف always equal, missing نمبر/تاریخ/نام‌ها stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,receiptNumber,date,receivedFrom,amount,currency=AFN|USD,purpose,paymentMethod,balance,receivedBy,phone,body");
            Add(x, "document.template_guarantee", "Templates",
                "Append a ضمانت‌نامه (guarantee letter) or English guarantee at the document end; the obligation comes only from the user and no liability is added, an amount needs its currency, ختم اعتبار never before the نامه date, missing ضامن/شخص/اعتبار/شاهدان stay listed placeholders. Journal-reversible while unchanged.",
                "language=fa|en (default fa),organization,to,guarantor,guarantorFather,person,personFather,subject,obligation,amount,currency=AFN|USD,body,date,validUntil,witnesses[],phone,attachments[]");
            Add(x, "selection.direction", "Formatting",
                "Set selected paragraphs to Persian/Dari RTL or English LTR: reading order, start alignment, proofing language and optional font (incl. complex-script font).",
                "language=fa|en|direction=rtl|ltr,alignment=start|justify|center|keep (default start),fontName(optional)");
            // review.accept_one/reject_one are registered ONCE in
            // OfficeCapabilityEngine (competitor lane) with the
            // read_document_map identity-key guard + pane review list;
            // this lane deliberately does not duplicate them.
            Add(x, "comment.delete_one", "Review",
                "Delete one comment by index, guarded by expected author/text. Cannot be journal-reverted.",
                "index,expectedAuthor,expectedText (at least one of expectedAuthor/expectedText required)");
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
            RequireWritable(doc);
            string preview = WordLane.PreviewText(id, a);
            // Every lane capability writes: refuse a read-only/protected
            // document before confirmation, not part-way through apply
            // (only templates/direction checked this before).
            RequireWritable(doc);
            if (id == "document.template_letter" ||
                id == "document.template_minutes" ||
                id == "document.template_inquiry" ||
                id == "document.template_proposal" ||
                id == "document.template_certificate" ||
                id == "document.template_contract" ||
                id == "document.template_petition" ||
                id == "document.template_introduction" ||
                id == "document.template_leave" ||
                id == "document.template_invitation" ||
                id == "document.template_notice" ||
                id == "document.template_resignation" ||
                id == "document.template_job_application" ||
                id == "document.template_commitment" ||
                id == "document.template_receipt" ||
                id == "document.template_guarantee")
                ValidateTemplateDates(a);
            var sel = app.Selection;
            switch (id)
            {
                case "document.template_letter":
                case "document.template_minutes":
                case "document.template_cv":
                case "document.template_inquiry":
                case "document.template_proposal":
                case "document.template_certificate":
                case "document.template_contract":
                case "document.template_petition":
                case "document.template_introduction":
                case "document.template_leave":
                case "document.template_invitation":
                case "document.template_notice":
                case "document.template_resignation":
                case "document.template_job_application":
                case "document.template_commitment":
                case "document.template_receipt":
                case "document.template_guarantee":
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
                    RequireNoReplies(comment);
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
                    string canonical = ValidateContentControlText(control,
                        WordLane.CleanField(
                            CapabilityArgs.RequiredText(a), "text", 4000,
                            false));
                    if (control.ShowingPlaceholderText)
                        return preview + "\nNew text: \"" +
                            WordReview.OneLine(canonical, 300) +
                            "\"\nCurrent text: (placeholder, no value)";
                    return preview + "\nNew text: \"" +
                        WordReview.OneLine(canonical, 300) +
                        "\"\nCurrent text: \"" +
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
            RequireWritable(doc);
            // Re-validate arguments at apply time, not only at preview.
            WordLane.PreviewText(id, a);
            RequireWritable(doc);
            if (id == "document.template_letter" ||
                id == "document.template_minutes" ||
                id == "document.template_inquiry" ||
                id == "document.template_proposal" ||
                id == "document.template_certificate" ||
                id == "document.template_contract" ||
                id == "document.template_petition" ||
                id == "document.template_introduction" ||
                id == "document.template_leave" ||
                id == "document.template_invitation" ||
                id == "document.template_notice" ||
                id == "document.template_resignation" ||
                id == "document.template_job_application" ||
                id == "document.template_commitment" ||
                id == "document.template_receipt" ||
                id == "document.template_guarantee")
                ValidateTemplateDates(a);
            switch (id)
            {
                case "document.template_letter":
                case "document.template_minutes":
                case "document.template_cv":
                case "document.template_inquiry":
                case "document.template_proposal":
                case "document.template_certificate":
                case "document.template_contract":
                case "document.template_petition":
                case "document.template_introduction":
                case "document.template_leave":
                case "document.template_invitation":
                case "document.template_notice":
                case "document.template_resignation":
                case "document.template_job_application":
                case "document.template_commitment":
                case "document.template_receipt":
                case "document.template_guarantee":
                    ApplyTemplate(doc, WordLane.PlanTemplate(id, a));
                    return true;
                case "selection.direction":
                    CheckSelectionPin(a, id, sel);
                    ApplyDirection(sel, WordLane.PlanDirection(a));
                    return true;
                case "comment.delete_one":
                {
                    int index = WordLane.GuardIndex(a, "index");
                    if (index > doc.Comments.Count)
                        throw new ArgumentException(
                            "That comment no longer exists.");
                    var comment = doc.Comments[index];
                    // Pinned count from preview: comments added or
                    // removed meanwhile shift every index.
                    var pinCount = a["_expectedCommentCount"];
                    if (pinCount != null &&
                        pinCount.Type == Newtonsoft.Json.Linq.JTokenType.Integer &&
                        (int)pinCount != doc.Comments.Count)
                        throw new InvalidOperationException(
                            "Comments changed since preview; not " +
                            "deleting. Re-read the document map.");
                    RequireNoReplies(comment);
                    WordLane.CheckCommentGuard(a, comment.Author,
                        CommentPinTextOf(comment));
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
                    CheckTargetPin(a, "table", table.Range.Start,
                        table.Rows.Count + "x" +
                            table.Columns.Count,
                        doc.Tables.Count,
                        table.Range.Text ?? "");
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
                    WordReview.CheckHeaderFooterPin(a,
                        section.Index,
                        id == "header.even_page"
                            ? "evenheader" : "evenfooter",
                        WordReviewCom.TrimStoryText(
                            target.Range.Text ?? ""),
                        target.LinkToPrevious,
                        setup.OddAndEvenPagesHeaderFooter != 0,
                        setup.DifferentFirstPageHeaderFooter != 0);
                    // CleanField is what the preview showed (trimmed,
                    // control/bidi-free); apply exactly that text.
                    string text = WordLane.CleanField(
                        CapabilityArgs.RequiredText(a), "text", 2000,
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
                    CheckSelectionPin(a, id, sel);
                    // Snapshot prior links so a failed verify can
                    // restore them instead of leaving a half-link.
                    var priorLinks = new System.Collections.Generic
                        .List<string[]>();
                    try
                    {
                        foreach (Word.Hyperlink prior in
                                 sel.Range.Hyperlinks)
                            priorLinks.Add(new[]
                            {
                                prior.Address ?? "",
                                prior.SubAddress ?? ""
                            });
                    }
                    catch { }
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
                    {
                        try
                        {
                            for (int i = sel.Range.Hyperlinks.Count;
                                 i >= 1; i--)
                                sel.Range.Hyperlinks[i].Delete();
                            foreach (string[] prior in priorLinks)
                                doc.Hyperlinks.Add(sel.Range,
                                    prior[0], prior[1],
                                    Type.Missing, Type.Missing);
                        }
                        catch { }
                        throw new InvalidOperationException(
                            "Bookmark hyperlink read-back verification failed; previous links restored.");
                    }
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
                    var noteRange = footnote
                        ? sel.Range.Footnotes[1].Range
                        : sel.Range.Endnotes[1].Range;
                    CheckTargetPin(a, id, noteRange.Start, "",
                        before, noteRange.Text ?? "");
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
                    // Absent/null text must not silently clear the
                    // control; explicit "" is the intentional clear.
                    string text = ValidateContentControlText(control,
                        WordLane.CleanField(
                            CapabilityArgs.RequiredText(a), "text", 4000,
                            false));
                    string oldText = control.Range.Text ?? "";
                    try
                    {
                        bool dropdown = control.Type ==
                            Word.WdContentControlType
                                .wdContentControlDropdownList;
                        bool combo = control.Type ==
                            Word.WdContentControlType
                                .wdContentControlComboBox;
                        if ((dropdown || combo) && text.Length > 0)
                        {
                            // Select the matching entry (by display
                            // Text or stored Value); raw Range.Text
                            // writes bypass the list. Combo boxes
                            // legally accept typed free text, and
                            // ValidateContentControlText already
                            // refused a non-entry for drop-downs.
                            var texts = new List<string>();
                            var values = new List<string>();
                            foreach (Word.ContentControlListEntry entry in
                                     control.DropdownListEntries)
                            {
                                texts.Add(entry.Text);
                                values.Add(entry.Value);
                            }
                            int index;
                            if (WordLane.TryResolveDropdownEntry(
                                    texts, values, text, out index))
                            {
                                control.DropdownListEntries[index + 1]
                                    .Select();
                                text = texts[index];
                            }
                            else
                                control.Range.Text = text;
                        }
                        else
                            control.Range.Text = text;
                        string landed = (control.Range.Text ?? "")
                            .TrimEnd('\r', '\a');
                        // Explicit clear redisplays the placeholder:
                        // Range.Text is the placeholder, which is the
                        // landed empty value, not a mismatch.
                        bool cleared = text.Length == 0 &&
                            control.ShowingPlaceholderText;
                        if (!cleared && !string.Equals(landed,
                                text.TrimEnd('\r', '\a'),
                                StringComparison.Ordinal))
                            throw new InvalidOperationException(
                                "Content-control text read-back " +
                                "verification failed.");
                    }
                    catch
                    {
                        try
                        {
                            control.Range.Text =
                                oldText.TrimEnd('\r', '\a');
                        }
                        catch { }
                        throw;
                    }
                    return true;
                }
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------ parts
        /// <summary>Template dates stay free text (Jalali month names
        /// are legitimate), but a purely numeric date/time that cannot
        /// exist (2026-13-40, 25:99) is a model error, not a letter:
        /// refuse it before confirmation/apply instead of printing it
        /// on an official template. Bracket placeholders pass.</summary>
        private static void ValidateTemplateDates(JObject a)
        {
            ValidateNumericDate(CapabilityArgs.S(a, "date", ""), "date");
            ValidateNumericDate(
                CapabilityArgs.S(a, "replyBy", ""), "replyBy");
            ValidateNumericDate(
                CapabilityArgs.S(a, "startDate", ""), "startDate");
            ValidateNumericDate(
                CapabilityArgs.S(a, "endDate", ""), "endDate");
            ValidateNumericDate(
                CapabilityArgs.S(a, "validFrom", ""), "validFrom");
            ValidateNumericDate(
                CapabilityArgs.S(a, "validUntil", ""), "validUntil");
            ValidateNumericDate(
                CapabilityArgs.S(a, "rsvpBy", ""), "rsvpBy");
            ValidateNumericDate(
                CapabilityArgs.S(a, "effectiveDate", ""),
                "effectiveDate");
            ValidateNumericDate(
                CapabilityArgs.S(a, "deadline", ""), "deadline");
            ValidateNumericTime(CapabilityArgs.S(a, "time", ""), "time");
            var decisions = a == null ? null : a["decisions"] as JArray;
            if (decisions != null)
                foreach (var item in decisions)
                {
                    var obj = item as JObject;
                    if (obj != null)
                        ValidateNumericDate(
                            CapabilityArgs.S(obj, "due", ""), "decisions.due");
                }
        }

        private static string NormalizeDigits(string value)
        {
            var chars = (value ?? "").Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] >= '\u06F0' && chars[i] <= '\u06F9')
                    chars[i] = (char)('0' + chars[i] - '\u06F0');
                else if (chars[i] >= '\u0660' && chars[i] <= '\u0669')
                    chars[i] = (char)('0' + chars[i] - '\u0660');
            }
            return new string(chars);
        }

        private static void ValidateNumericDate(string raw, string key)
        {
            string value = NormalizeDigits(raw);
            if (value.Length == 0 || value.StartsWith("[", StringComparison.Ordinal))
                return;
            var parts = value.Split('-', '/', '.');
            if (parts.Length != 3) return; // month-name dates stay free text
            int[] n = new int[3];
            for (int i = 0; i < 3; i++)
                if (!int.TryParse(parts[i], out n[i]) ||
                    parts[i].Length == 0 || parts[i].Length > 4)
                    return; // not a purely numeric date
            bool ok;
            if (parts[0].Length == 4)
            {
                // Year first (Gregorian or Jalali): month 1..12, day
                // within that month (Esfand allowed 30 for leap years).
                int year = n[0], month = n[1], day = n[2];
                // Jalali years get the exact calendar: 1404/12/30
                // does not exist (1404 is not a leap year) and must
                // not print on an official letter; the old
                // month<=6?31:30 shape allowed every Esfand 30.
                ok = year >= 1200 && year <= 1600
                    ? Agent.Database.JalaliCalendar.IsValid(
                        year, month, day)
                    : month >= 1 && month <= 12 && day >= 1 &&
                      day <= DateTime.DaysInMonth(
                          Math.Min(Math.Max(year, 1), 9999),
                          Math.Min(Math.Max(month, 1), 12));
            }
            else
            {
                // Day/month/year or month/day/year: one of the first
                // two must be a month and the other a day.
                ok = (n[0] >= 1 && n[0] <= 31 && n[1] >= 1 && n[1] <= 12) ||
                     (n[0] >= 1 && n[0] <= 12 && n[1] >= 1 && n[1] <= 31);
            }
            if (!ok)
                throw new ArgumentException(key + " '" + raw.Trim() +
                    "' is not a possible calendar date.");
        }

        private static void ValidateNumericTime(string raw, string key)
        {
            string value = NormalizeDigits(raw);
            var parts = value.Split(':');
            if (parts.Length != 2 && parts.Length != 3) return;
            int hour, minute, second = 0;
            if (!int.TryParse(parts[0], out hour) ||
                !int.TryParse(parts[1], out minute) ||
                (parts.Length == 3 &&
                 !int.TryParse(parts[2], out second)))
                return;
            if (hour < 0 || hour > 23 || minute < 0 || minute > 59 ||
                second < 0 || second > 59)
                throw new ArgumentException(key + " '" + raw.Trim() +
                    "' is not a possible time of day.");
        }

        /// <summary>A locked control, or a drop-down list value that is
        /// not one of its entries, must refuse before any mutation:
        /// Word would otherwise fail (or silently keep the old value)
        /// after the write was reported attempted. Returns the
        /// canonical display text to write: an entry Value match
        /// (KBL) resolves to its Text (کابل), which is what
        /// Range.Text holds and read-back compares. Combo boxes
        /// accept custom text by design, so an unmatched combo
        /// value passes through unchanged.</summary>
        private static string ValidateContentControlText(
            Word.ContentControl control, string text)
        {
            bool locked = false;
            try { locked = control.LockContents; } catch { }
            if (locked)
                throw new InvalidOperationException(
                    "That content control's contents are locked.");
            bool dropdown = control.Type ==
                Word.WdContentControlType.wdContentControlDropdownList;
            bool combo = control.Type ==
                Word.WdContentControlType.wdContentControlComboBox;
            if ((!dropdown && !combo) || text.Length == 0)
                return text;
            var entries = new List<KeyValuePair<string, string>>();
            foreach (Word.ContentControlListEntry entry in
                     control.DropdownListEntries)
                entries.Add(new KeyValuePair<string, string>(
                    entry.Text ?? "", entry.Value ?? ""));
            string canonical = WordLane.ResolveDropdownEntryText(
                entries, text);
            if (canonical != null) return canonical;
            if (combo) return text;
            throw new ArgumentException(
                "Text '" + text + "' is not one of that drop-down " +
                "list's entries; refusing to write a value outside the list.");
        }

        /// <summary>Writable precheck shared by every Word write
        /// path: refuse read-only/protected before confirmation and
        /// again at apply, never half-way through a mutation.</summary>
        public static void RequireWritable(Word.Document doc)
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

        // Irreversible selection-target deletes (table/footnote)
        // re-resolve from the live selection at apply: clicking
        // into a different table/note while confirmation is open
        // deleted the wrong target and count-1 read-back passed.
        // Preview pins identity (kind+start+shape+count+text
        // hash, like comment.delete_one); apply refuses on drift.
        internal static string TargetPinIdentity(string kind,
            int start, string shape, int count)
        {
            return kind + "|" + start + "|" + shape + "|" + count;
        }

        private static void CheckTargetPin(JObject a, string kind,
            int start, string shape, int count, string text)
        {
            var pin = a["_expectedTargetHash"];
            if (pin == null ||
                pin.Type != JTokenType.String) return;
            string expected = WordLane.CommentPinHash(
                TargetPinIdentity(kind, start, shape, count), text);
            if (!string.Equals((string)pin, expected,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The " + kind + " changed since preview; not " +
                    "deleting a different target. Re-read the " +
                    "document map and try again.");
        }

        // Selection-target writes (direction/bookmark link)
        // re-resolve from the live selection at apply: a click
        // elsewhere while confirmation is open reformatted /
        // linked whatever was selected then, not the previewed
        // text. Preview pins start+end+story+bounded text hash
        // (story matters: header text can share offsets+text
        // with the main story); apply refuses on drift.
        internal static string SelectionPinIdentity(string kind,
            int start, int end, int story)
        {
            return kind + "|sel|" + start + "|" + end + "|" + story;
        }

        internal static string SelectionPinText(Word.Selection sel)
        {
            // Full text (db0937b): a 2000-char prefix pin let a
            // same-length selection differing only after char
            // 2000 pass, and the bound could split a surrogate.
            return sel.Range.Text ?? "";
        }

        private static void CheckSelectionPin(JObject a,
            string kind, Word.Selection sel)
        {
            var pin = a["_expectedTargetHash"];
            if (pin == null ||
                pin.Type != JTokenType.String) return;
            string expected = WordLane.CommentPinHash(
                SelectionPinIdentity(kind, sel.Start, sel.End,
                    (int)sel.Range.StoryType),
                SelectionPinText(sel));
            if (!string.Equals((string)pin, expected,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The Word selection changed since preview; " +
                    "not applying " + kind + " to a different " +
                    "selection. Re-select the text and try again.");
        }

        private static Word.Table ContainingTable(Word.Selection sel)
        {
            if (sel.Tables.Count < 1)
                throw new InvalidOperationException(
                    "Selection is not inside a table.");
            var table = sel.Tables[1];
            // doc.Tables.Count (the delete read-back) counts only
            // main-story top-level tables: deleting a header/footer/
            // textbox or nested table succeeded and then false-failed
            // verification with no rollback. Refuse those up front,
            // at preview and apply alike.
            int nesting = 1;
            try
            {
                nesting = Convert.ToInt32(table.GetType().InvokeMember(
                    "NestingLevel",
                    System.Reflection.BindingFlags.GetProperty,
                    null, table, null));
            }
            catch { }
            if (table.Range.StoryType !=
                    Word.WdStoryType.wdMainTextStory || nesting != 1)
                throw new InvalidOperationException(
                    "Only a top-level table in the main document text " +
                    "can be deleted this way; header/footer, textbox " +
                    "and nested tables are refused.");
            return table;
        }

        /// <summary>A comment with replies: Delete() vs
        /// DeleteRecursively() cascade behaviour was never checked,
        /// so the count-1 read-back could false-fail after mutation
        /// (or orphan replies undisclosed). Refuse explicitly;
        /// delete the replies first or use comment.delete_all.</summary>
        private static void RequireNoReplies(Word.Comment comment)
        {
            int replies = 0;
            try
            {
                object collection = comment.GetType().InvokeMember(
                    "Replies",
                    System.Reflection.BindingFlags.GetProperty,
                    null, comment, null);
                if (collection != null)
                    replies = Convert.ToInt32(
                        collection.GetType().InvokeMember("Count",
                            System.Reflection.BindingFlags.GetProperty,
                            null, collection, null));
            }
            catch { }
            if (replies > 0)
                throw new InvalidOperationException(
                    "This comment has " + replies + " repl" +
                    (replies == 1 ? "y" : "ies") +
                    "; delete the replies first or use " +
                    "comment.delete_all.");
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
            // Snapshot every property this call can touch: a verify
            // failure on a later property must not leave the earlier
            // ones applied to a document-wide style.
            string oldFont = style.Font.Name;
            string oldFontBi = null;
            try { oldFontBi = style.Font.NameBi; } catch { }
            float oldSize = style.Font.Size;
            float oldSizeBi = 0;
            try { oldSizeBi = style.Font.SizeBi; } catch { }
            int oldBold = style.Font.Bold;
            int oldBoldBi = 0;
            try { oldBoldBi = style.Font.BoldBi; } catch { }
            var oldColor = style.Font.Color;
            float oldSpaceAfter = style.ParagraphFormat.SpaceAfter;
            try
            {
            string font = WordLane.CleanField(CapabilityArgs.S(a, "fontName", ""), "fontName", 100, false);
            if (font.Length > 0)
            {
                style.Font.Name = font;
                // Complex-script font: Dari text renders with
                // NameBi, so a swallowed failure here left Persian
                // in the old font while Font.Name claimed the new.
                style.Font.NameBi = font;
            }
            if (CapabilityArgs.Has(a, "fontSize"))
            {
                float size = (float)CapabilityArgs.D(
                    a, "fontSize", 11, 6, 96);
                style.Font.Size = size;
                style.Font.SizeBi = size;
            }
            if (CapabilityArgs.Has(a, "bold"))
            {
                int bold = CapabilityArgs.B(a, "bold") ? -1 : 0;
                style.Font.Bold = bold;
                style.Font.BoldBi = bold;
            }
            // ValidateStyleChanges trims the colour (" #FF0000 "
            // passes preview); apply the same trimmed value, or the
            // font/size/bold already applied document-wide and then
            // ColorOle threw on the padded string, half-applying.
            string color = CapabilityArgs.S(a, "color", "").Trim();
            if (color.Length > 0)
                style.Font.Color =
                    (Word.WdColor)CapabilityArgs.ColorOle(color);
            if (CapabilityArgs.Has(a, "spaceAfter"))
                style.ParagraphFormat.SpaceAfter =
                    (float)CapabilityArgs.D(a, "spaceAfter", 6, 0, 500);
            // Read back the values Word actually stored,
            // complex-script font included.
            if (font.Length > 0 &&
                (!string.Equals(style.Font.Name, font,
                     StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(style.Font.NameBi, font,
                     StringComparison.OrdinalIgnoreCase)))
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
            catch (Exception ex)
            {
                bool rolledBack = true;
                try
                {
                    if (oldFont != null) style.Font.Name = oldFont;
                    if (oldFontBi != null) style.Font.NameBi = oldFontBi;
                    if (oldSize > 0) style.Font.Size = oldSize;
                    if (oldSizeBi > 0) style.Font.SizeBi = oldSizeBi;
                    style.Font.Bold = oldBold;
                    style.Font.BoldBi = oldBoldBi;
                    style.Font.Color = oldColor;
                    style.ParagraphFormat.SpaceAfter = oldSpaceAfter;
                }
                catch { rolledBack = false; }
                throw new InvalidOperationException(
                    "Style modify failed (" + ex.Message + "); " +
                    (rolledBack
                        ? "the style was rolled back to its previous values."
                        : "rollback also failed — the style may be partially changed; inspect it before retrying."),
                    ex);
            }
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
            // A contents-locked control must not preview as
            // writable; refuse at preview and apply alike.
            if (found.LockContents)
                throw new InvalidOperationException(
                    "Content control '" + key +
                    "' is locked against editing (LockContents).");
            return found;
        }

        private static void ApplyDirection(Word.Selection sel,
            WordDirectionPlan plan)
        {
            if (sel.Paragraphs.Count > WordLane.MaxDirectionParagraphs)
                throw new ArgumentException(
                    "Selection spans too many paragraphs.");
            // Snapshot per paragraph (a mixed selection has no single
            // ParagraphFormat value) plus language/font, so a verify
            // failure restores the selection instead of leaving it
            // half-flipped.
            var oldOrders = new List<Word.WdReadingOrder>();
            var oldAlignments = new List<Word.WdParagraphAlignment>();
            for (int i = 1; i <= sel.Paragraphs.Count; i++)
            {
                oldOrders.Add(sel.Paragraphs[i].Format.ReadingOrder);
                oldAlignments.Add(sel.Paragraphs[i].Format.Alignment);
            }
            var oldLanguage = sel.Range.LanguageID;
            string oldFont = null, oldFontBi = null;
            try { oldFont = sel.Font.Name; } catch { }
            try { oldFontBi = sel.Font.NameBi; } catch { }
            try
            {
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
            // Latin, other-script and complex-script proofing
            // languages all follow the direction plan.
            sel.Range.LanguageIDOther = (Word.WdLanguageID)plan.LanguageId;
            try { ((dynamic)sel.Range).LanguageIDBi = (Word.WdLanguageID)plan.LanguageId; } catch { /* pre-LanguageIDBi Word */ }
            if (plan.FontName != null)
            {
                sel.Font.Name = plan.FontName;
                // Complex-script font: without NameBi, Dari text keeps the
                // old font even though Font.Name changed. A failure
                // here must surface, not be swallowed as success.
                sel.Font.NameBi = plan.FontName;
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
            if (plan.FontName != null &&
                (!string.Equals(sel.Font.Name, plan.FontName,
                     StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(sel.Font.NameBi, plan.FontName,
                     StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(
                    "Direction font read-back verification failed " +
                    "(complex-script font included); inspect the " +
                    "selected paragraphs before retrying.");
            }
            catch
            {
                try
                {
                    for (int i = 1; i <= sel.Paragraphs.Count &&
                                    i <= oldOrders.Count; i++)
                    {
                        sel.Paragraphs[i].Format.ReadingOrder =
                            oldOrders[i - 1];
                        sel.Paragraphs[i].Format.Alignment =
                            oldAlignments[i - 1];
                    }
                    sel.Range.LanguageID = oldLanguage;
                    if (oldFont != null) sel.Font.Name = oldFont;
                    if (oldFontBi != null) sel.Font.NameBi = oldFontBi;
                }
                catch { }
                throw;
            }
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
            // Insertion point is before the final paragraph mark
            // (Content.End - 1, as the journal snapshot treats it):
            // starting cleanup at Content.End left an extra blank
            // paragraph after a failed template that Reject could
            // not remove either.
            int cleanupStart = blank ? 0 : doc.Content.End - 1;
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
                    // Dari glyphs take SizeBi/BoldBi: without them
                    // the style's complex-script size/bold survived
                    // and a bold subject was not bold in Persian.
                    range.Font.SizeBi = design.FontSize;
                    range.Font.Bold = design.Bold || item.Bold ? -1 : 0;
                    range.Font.BoldBi =
                        design.Bold || item.Bold ? -1 : 0;
                    range.Font.Name = design.FontName;
                    range.Font.NameBi = design.FontName;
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
