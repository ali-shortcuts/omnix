using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;
using Excel = Microsoft.Office.Interop.Excel;
using Word = Microsoft.Office.Interop.Word;
using Ppt = Microsoft.Office.Interop.PowerPoint;
using Office = Microsoft.Office.Core;

namespace OMNIX.Core.Context
{
    public sealed class OfficeCapabilityDescriptor
    {
        public HostType Host { get; set; }
        public string Id { get; set; }
        public string Category { get; set; }
        public string Description { get; set; }
        /// <summary>Persian (Dari) description where provided; the expanded
        /// Excel catalog is bilingual, older descriptors are English-only.</summary>
        public string DescriptionFa { get; set; }
        public string Arguments { get; set; }
    }

    /// <summary>
    /// The model sees a truthful, queryable capability catalog instead of an "execute anything"
    /// escape hatch. Every listed capability is implemented through the Office Object Model and
    /// every mutation still crosses the normal OMNIX preview/confirmation boundary.
    /// </summary>
    /// <summary>Persian framing for capability write previews. The
    /// exact argument/safety detail stays verbatim (it must not be
    /// paraphrased before approval); the title/summary/labels around
    /// it follow the selected language instead of English-only.</summary>
    internal static class CapabilityPreviewText
    {
        public static string TitleFa(string host, string id)
        {
            return host + " — قابلیت " + id;
        }

        public static string SummaryFa(string host, string id)
        {
            return "اجرای قابلیت " + id + " در " + host;
        }

        public static string DetailsFa(string beforeFa, string afterDetail)
        {
            return "قبل: " + beforeFa +
                   "\nبعد — تغییرات دقیق (متن دقیق آرگومان‌ها):\n" +
                   (afterDetail ?? "");
        }

        public static string DetailsEn(string before, string afterDetail)
        {
            return "Before: " + before +
                   "\nAfter — exact changes:\n" + (afterDetail ?? "");
        }
    }

    public static class OfficeCapabilityRegistry
    {
        private static readonly List<OfficeCapabilityDescriptor> Items = Build();

        public static IReadOnlyList<OfficeCapabilityDescriptor> ForHost(HostType host)
        {
            return Items.Where(x => x.Host == host).ToList();
        }

        public static bool Exists(HostType host, string id)
        {
            return Items.Any(x => x.Host == host && string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        // One language at a time: the model-facing default stays
        // English; the Learn/Reference page passes its picker language
        // and gets Persian framing + the Dari description where one
        // exists (never "English | fa: Persian" side by side, and the
        // English page no longer carries the fa text either). The
        // nextOffset= token stays canonical in both: the page parses
        // it for paging, then strips it from what the user reads.
        public static string Search(HostType host, string query, int offset,
            string language = "en")
        {
            bool fa = Localization.Strings.IsPersian(language);
            query = (query ?? "").Trim();
            var matches = Items.Where(x => x.Host == host &&
                (query.Length == 0 ||
                 x.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 x.Category.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 x.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 (x.DescriptionFa != null &&
                  x.DescriptionFa.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)))
                .OrderBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offset = Math.Max(0, offset);
            int take = Math.Min(50, Math.Max(0, matches.Count - offset));
            var sb = new StringBuilder();
            if (fa)
                sb.AppendLine(Localization.BidiText.LocalizeDigits(
                    "برنامه=" + host + "؛ قابلیت‌های پیاده‌سازی‌شده=" +
                    Items.Count(x => x.Host == host) +
                    "؛ نتیجه‌ها=" + matches.Count +
                    "؛ شروع صفحه=" + offset, true));
            else
                sb.AppendLine("Host=" + host + "; implementedCapabilities=" + Items.Count(x => x.Host == host) +
                              "; matches=" + matches.Count + "; offset=" + offset);
            foreach (var item in matches.Skip(offset).Take(take))
                sb.AppendLine(item.Id + " | " + item.Category + " | " +
                              (fa && !string.IsNullOrEmpty(item.DescriptionFa)
                                  ? item.DescriptionFa : item.Description) +
                              (fa ? " | آرگومان‌ها: " : " | args: ") + item.Arguments +
                              (fa ? " | روبان: " : " | ribbon: ") +
                              OfficeRibbonMap.LocationFor(host, item.Id));
            sb.AppendLine("nextOffset=" + (offset + take < matches.Count ? (offset + take).ToString() : "none"));
            // Tab/group/control names are searchable too: "Sort", "Data" or
            // "PivotTable" finds the mapped control and its wiring even when
            // no capability id contains the word. Bounded to one page.
            if (query.Length > 0)
            {
                var mapMatches = OfficeRibbonMap.ForHost(host).Where(e =>
                    e.Tab.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    e.Group.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    e.Control.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    .Take(15).ToList();
                if (mapMatches.Count > 0)
                {
                    sb.AppendLine(fa
                        ? "نتیجه‌های نقشهٔ روبان (show_office_tool تب دقیق را فعال می‌کند؛ اجرا با همان قابلیت/ابزار سیم‌کشی‌شده می‌ماند):"
                        : "Ribbon map matches (show_office_tool activates the exact tab; execution stays with the wired capability/tool):");
                    foreach (var e in mapMatches)
                        sb.AppendLine(OfficeRibbonMap.Describe(e));
                }
            }
            sb.AppendLine(fa
                ? "فقط قابلیت‌های فهرست‌شده در اینجا قابل اجرا هستند. Trust Center، اجرای ماکرو/VBA، شل/فایل دلخواه و ExecuteMso بدون محدودیت عمداً در دسترس نیستند."
                : "Only capabilities listed here are executable. Trust Center, macro/VBA execution, arbitrary shell/files, and unrestricted ExecuteMso are intentionally not exposed.");
            return sb.ToString();
        }

        private static OfficeCapabilityDescriptor C(HostType host, string id, string category, string description, string args)
        {
            return new OfficeCapabilityDescriptor { Host = host, Id = id, Category = category, Description = description, Arguments = args };
        }

        private static List<OfficeCapabilityDescriptor> Build()
        {
            var x = new List<OfficeCapabilityDescriptor>();

            // Excel — workbook/worksheet/range/data/layout/analysis/presentation surface.
            x.Add(C(HostType.Excel,"worksheet.add","Worksheet","Add a new worksheet without overwriting an existing one.","name"));
            x.Add(C(HostType.Excel,"worksheet.rename","Worksheet","Rename an existing worksheet.","sheet,newName"));
            x.Add(C(HostType.Excel,"worksheet.move","Worksheet","Move a worksheet to a one-based position.","sheet,index"));
            x.Add(C(HostType.Excel,"worksheet.visibility","Worksheet","Show, hide, or very-hide a worksheet.","sheet,state=visible|hidden|veryHidden"));
            x.Add(C(HostType.Excel,"worksheet.tab_color","Worksheet","Set worksheet tab color.","sheet,color=#RRGGBB"));
            x.Add(C(HostType.Excel,"sheet.heading","Layout","Create a separate framed title in an EMPTY range above the data table. Refuses to overwrite content.","sheet,address,text"));
            x.Add(C(HostType.Excel,"range.clear_contents","Range","Clear values/formulas but keep formatting.","sheet,address"));
            x.Add(C(HostType.Excel,"range.clear_formats","Range","Clear formatting but keep values/formulas.","sheet,address"));
            x.Add(C(HostType.Excel,"range.insert_rows","Range","Insert entire rows at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.delete_rows","Range","Delete entire rows at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.insert_columns","Range","Insert entire columns at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.delete_columns","Range","Delete entire columns at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.merge","Range","Merge a bounded contiguous range.","sheet,address"));
            x.Add(C(HostType.Excel,"range.unmerge","Range","Unmerge a bounded range.","sheet,address"));
            x.Add(C(HostType.Excel,"range.autofit","Layout","AutoFit rows and/or columns.","sheet,address,rows=true|false,columns=true|false"));
            x.Add(C(HostType.Excel,"range.column_width","Layout","Set column width for target columns.","sheet,address,width"));
            x.Add(C(HostType.Excel,"range.row_height","Layout","Set row height for target rows.","sheet,address,height"));
            x.Add(C(HostType.Excel,"range.hide_rows","Layout","Hide or unhide target rows.","sheet,address,hidden=true|false"));
            x.Add(C(HostType.Excel,"range.hide_columns","Layout","Hide or unhide target columns.","sheet,address,hidden=true|false"));
            x.Add(C(HostType.Excel,"range.find_replace","Editing","Find/replace within a bounded range.","sheet,address,find,replace,matchCase=false"));
            x.Add(C(HostType.Excel,"range.remove_duplicates","Data","Remove duplicate rows using one-based column indices relative to the range.","sheet,address,columns=[1,2],hasHeader=true"));
            x.Add(C(HostType.Excel,"validation.list","Data Validation","Apply list validation to a range.","sheet,address,source"));
            x.Add(C(HostType.Excel,"validation.clear","Data Validation","Remove data validation from a range.","sheet,address"));
            x.Add(C(HostType.Excel,"filter.apply","Filter","Apply AutoFilter criteria to one field of a range/table.","sheet,address,field,criteria"));
            x.Add(C(HostType.Excel,"filter.clear","Filter","Clear active worksheet filters.","sheet"));
            x.Add(C(HostType.Excel,"sort.range","Sort","Sort a rectangular range by a key column.","sheet,address,keyColumn,descending=false,hasHeader=true"));
            x.Add(C(HostType.Excel,"window.freeze_panes","View","Freeze panes above/left of the target cell.","sheet,address"));
            x.Add(C(HostType.Excel,"window.unfreeze_panes","View","Remove frozen panes.","sheet"));
            x.Add(C(HostType.Excel,"name.define","Names","Create/update a workbook-level named range.","name,sheet,address"));
            x.Add(C(HostType.Excel,"name.delete","Names","Delete a workbook-level defined name.","name"));
            x.Add(C(HostType.Excel,"hyperlink.add","Links","Add a hyperlink (https/http/mailto/#anchor only) to a cell/range.","sheet,address,url,text"));
            x.Add(C(HostType.Excel,"note.add","Notes","Add or replace a legacy cell note/comment.","sheet,address,text"));
            x.Add(C(HostType.Excel,"note.delete","Notes","Delete a legacy cell note/comment.","sheet,address"));
            x.Add(C(HostType.Excel,"table.create","Table","Create an Excel ListObject from an existing range.","sheet,address,name,style=TableStyleMedium2"));
            x.Add(C(HostType.Excel,"table.delete","Table","Unlist or delete a named table.","sheet,name,deleteData=false"));
            x.Add(C(HostType.Excel,"chart.create","Chart","Create a chart from a source range.","sheet,address,name,type=column|bar|line|pie,title"));
            x.Add(C(HostType.Excel,"chart.delete","Chart","Delete a named embedded chart.","sheet,name"));
            x.Add(C(HostType.Excel,"chart.title","Chart","Set chart title text.","sheet,name,title"));
            x.Add(C(HostType.Excel,"page.orientation","Page Layout","Set portrait or landscape orientation.","sheet,orientation=portrait|landscape"));
            x.Add(C(HostType.Excel,"page.fit","Page Layout","Fit worksheet printout to pages wide/tall.","sheet,pagesWide,pagesTall"));
            x.Add(C(HostType.Excel,"print_area.set","Page Layout","Set worksheet print area.","sheet,address"));
            x.Add(C(HostType.Excel,"print_area.clear","Page Layout","Clear worksheet print area.","sheet"));

            // Word — content, formatting, document structure, review and layout.
            x.Add(C(HostType.Word,"paragraph.write","Document Structure","Write one exact paragraph with inspected expectedBefore; append without gaps and apply a native title/heading/body style. Blank-document guard available.","paragraph,text,expectedBefore,role=title|heading|body,rtl=true|false,requireBlankDocument=true|false"));
            x.Add(C(HostType.Word,"text.insert_before","Editing","Insert text before current selection.","text"));
            x.Add(C(HostType.Word,"text.insert_after","Editing","Insert text after current selection.","text"));
            x.Add(C(HostType.Word,"text.find_replace","Editing","Find/replace plain text within the main document story (wildcards off). Preview shows the exact match count; plain-text replacements are journal-reversible.","find,replace,matchCase=false,wholeWord=false"));
            x.Add(C(HostType.Word,"selection.font","Formatting","Format current selection font.","name,size,bold,italic,underline,color=#RRGGBB"));
            x.Add(C(HostType.Word,"selection.paragraph","Formatting","Format current selection paragraphs.","alignment=left|center|right|justify,spaceBefore,spaceAfter,lineSpacing"));
            x.Add(C(HostType.Word,"selection.style","Styles","Apply a named Word style to current selection.","style"));
            x.Add(C(HostType.Word,"selection.bullets","Lists","Apply/remove bullets on selected paragraphs.","enabled=true|false"));
            x.Add(C(HostType.Word,"selection.numbering","Lists","Apply/remove numbering on selected paragraphs.","enabled=true|false"));
            x.Add(C(HostType.Word,"table.insert","Tables","Insert a table at current selection.","rows,columns"));
            x.Add(C(HostType.Word,"table.add_row","Tables","Add a row to a selected/containing table.","position=after|before"));
            x.Add(C(HostType.Word,"table.add_column","Tables","Add a column to a selected/containing table.","position=after|before"));
            x.Add(C(HostType.Word,"table.autofit","Tables","AutoFit selected/containing table.","mode=content|window|fixed"));
            x.Add(C(HostType.Word,"break.page","Document Structure","Insert a page break at current selection.",""));
            x.Add(C(HostType.Word,"break.section","Document Structure","Insert a section break.","type=nextPage|continuous|evenPage|oddPage"));
            x.Add(C(HostType.Word,"header.set","Headers/Footers","Set primary header text for current section. Preview shows current header text; text-only headers are journal-reversible.","text"));
            x.Add(C(HostType.Word,"footer.set","Headers/Footers","Set primary footer text for current section. Preview shows current footer text; text-only footers are journal-reversible.","text"));
            x.Add(C(HostType.Word,"bookmark.add","Bookmarks","Create/replace a bookmark at current selection.","name"));
            x.Add(C(HostType.Word,"bookmark.delete","Bookmarks","Delete a bookmark.","name"));
            x.Add(C(HostType.Word,"comment.add","Review","Add a comment to current selection.","text"));
            x.Add(C(HostType.Word,"hyperlink.add","Links","Add hyperlink (https/http/mailto/#anchor only) to current selection.","url,text"));
            x.Add(C(HostType.Word,"review.track_changes","Review","Enable or disable Track Changes.","enabled=true|false"));
            x.Add(C(HostType.Word,"review.accept_all","Review","Accept all revisions in active document. Preview lists the tracked changes first (read_document_map lists them without changing anything); accepting cannot be journal-reverted.",""));
            x.Add(C(HostType.Word,"review.reject_all","Review","Reject all revisions in active document. Preview lists the tracked changes first (read_document_map lists them without changing anything); rejecting cannot be journal-reverted.",""));
            x.Add(C(HostType.Word,"review.accept_one","Review","Accept ONE tracked change by its 1-based index from the read_document_map review list. Pass key=<key from the list> so a shifted index cannot accept the wrong revision; preview shows that exact revision; accepting cannot be journal-reverted.","index,key"));
            x.Add(C(HostType.Word,"review.reject_one","Review","Reject ONE tracked change by its 1-based index from the read_document_map review list. Pass key=<key from the list> so a shifted index cannot reject the wrong revision; preview shows that exact revision; rejecting cannot be journal-reverted.","index,key"));
            x.Add(C(HostType.Word,"page.orientation","Page Layout","Set current section orientation.","orientation=portrait|landscape"));
            x.Add(C(HostType.Word,"page.margins","Page Layout","Set current section margins in points.","top,bottom,left,right"));
            x.Add(C(HostType.Word,"page.columns","Page Layout","Set text column count in current section.","count"));
            x.Add(C(HostType.Word,"field.insert","Fields","Insert a document-local Word field (PAGE, NUMPAGES, DATE, SEQ name, REF bookmark; no external-file/macro fields) at current selection.","code"));
            x.Add(C(HostType.Word,"footnote.add","References","Add a footnote at current selection.","text"));
            x.Add(C(HostType.Word,"endnote.add","References","Add an endnote at current selection.","text"));

            // PowerPoint — slides, shapes, text, tables, alignment, notes, animation.
            x.Add(C(HostType.PowerPoint,"slide.add","Slides","Add a slide at a one-based position.","index,layout=blank|title|text"));
            x.Add(C(HostType.PowerPoint,"slide.delete","Slides","Delete a slide.","slide"));
            x.Add(C(HostType.PowerPoint,"slide.duplicate","Slides","Duplicate a slide.","slide"));
            x.Add(C(HostType.PowerPoint,"slide.move","Slides","Move a slide to a one-based position.","slide,index"));
            x.Add(C(HostType.PowerPoint,"slide.background","Design","Set solid slide background color.","slide,color=#RRGGBB"));
            x.Add(C(HostType.PowerPoint,"shape.textbox","Shapes","Add a text box.","slide,left,top,width,height,text"));
            x.Add(C(HostType.PowerPoint,"shape.add","Shapes","Add a whitelisted AutoShape (rectangle, ellipse, line, roundedRectangle, arrow, triangle, diamond, pentagon, hexagon, octagon, heart, cloud, sun, moon, chevron, cube, cylinder, donut, parallelogram, trapezoid, cross, leftArrow, upArrow, downArrow).","slide,type,left,top,width,height"));
            x.Add(C(HostType.PowerPoint,"shape.delete","Shapes","Delete a shape by one-based index or name.","slide,shape"));
            x.Add(C(HostType.PowerPoint,"shape.text","Text","Set shape text.","slide,shape,text"));
            x.Add(C(HostType.PowerPoint,"shape.position","Shapes","Set shape position and size.","slide,shape,left,top,width,height"));
            x.Add(C(HostType.PowerPoint,"shape.format","Shapes","Format fill/line/text for a shape.","slide,shape,fillColor,lineColor,fontColor,fontSize,bold"));
            x.Add(C(HostType.PowerPoint,"shape.zorder","Shapes","Move shape front/back.","slide,shape,position=front|back|forward|backward"));
            x.Add(C(HostType.PowerPoint,"shape.align","Arrange","Align selected shape against slide.","slide,shape,alignment=left|center|right|top|middle|bottom"));
            x.Add(C(HostType.PowerPoint,"table.add","Tables","Add a table to a slide.","slide,rows,columns,left,top,width,height"));
            x.Add(C(HostType.PowerPoint,"table.cell_text","Tables","Set table cell text.","slide,shape,row,column,text"));
            x.Add(C(HostType.PowerPoint,"notes.set","Notes","Set speaker notes body.","slide,text"));
            x.Add(C(HostType.PowerPoint,"hyperlink.add","Links","Add hyperlink (https/http/mailto/#anchor only) to a shape.","slide,shape,url"));
            x.Add(C(HostType.PowerPoint,"animation.fade","Animations","Add a fade entrance animation to a shape.","slide,shape"));
            x.Add(C(HostType.PowerPoint,"transition.fade","Transitions","Apply a fade transition to a slide.","slide"));
            x.AddRange(OfficeCapabilityExtensions.Descriptors());
            x.AddRange(OfficeCapabilityWordLane.Descriptors());
            return x;
        }
    }

    internal static class CapabilityArgs
    {
        public static JObject Obj(string json)
        {
            try { return string.IsNullOrWhiteSpace(json) ? new JObject() : OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(json); }
            catch { throw new ArgumentException("Capability arguments must be valid JSON."); }
        }

        public static string S(JObject o, string key, string fallback = "")
        {
            // Explicit JSON null means absent, exactly as the preview
            // validators treat it: otherwise {"top":null} passed
            // preview, then apply wrote left and threw on top
            // (partial apply after confirmation).
            var t=o==null?null:o[key];
            return t==null||t.Type==JTokenType.Null ? fallback : t.ToString();
        }
        // Presence means a real value: an explicit JSON null is absent,
        // exactly as preview validators treat it. A bare a[key]!=null
        // check let {"bold":null} unbold and {"fontSize":null} reset
        // the size to the fallback at apply, unseen in the preview.
        public static bool Has(JObject o,string key)
        {
            var t=o==null?null:o[key];
            return t!=null && t.Type!=JTokenType.Null;
        }
        public static int I(JObject o,string key,int fallback,int min,int max)
        {
            int v; if(!HostGuards.TryParseIntArg(S(o,key,fallback.ToString(CultureInfo.InvariantCulture)),out v)||v<min||v>max)
                throw new ArgumentException(key+" must be between "+min+" and "+max+"."); return v;
        }
        public static double D(JObject o,string key,double fallback,double min,double max)
        {
            double v; if(!HostGuards.TryParseDoubleArg(S(o,key,fallback.ToString(CultureInfo.InvariantCulture)),out v)||double.IsNaN(v)||double.IsInfinity(v)||v<min||v>max)
                throw new ArgumentException(key+" must be between "+min+" and "+max+"."); return v;
        }
        public static bool B(JObject o,string key,bool fallback=false)
        {
            var t=o==null?null:o[key]; if(t==null||t.Type==JTokenType.Null) return fallback; bool v; if(bool.TryParse(t.ToString(),out v)) return v;
            string raw=HostGuards.NormalizeNumericText(t.ToString().Trim());
            if(raw=="1") return true; if(raw=="0") return false;
            throw new ArgumentException(key+" must be true or false.");
        }
        public static int ColorOle(string raw)
        {
            if(string.IsNullOrWhiteSpace(raw)||raw.Length!=7||raw[0]!='#'||!raw.Substring(1).All(Uri.IsHexDigit))
                throw new ArgumentException("Color must be #RRGGBB.");
            return System.Drawing.ColorTranslator.ToOle(System.Drawing.ColorTranslator.FromHtml(raw));
        }
        // Registry ids are lowercase and Exists() is case-insensitive, but the
        // Apply switches are not: normalize once so "Worksheet.Add" cannot pass
        // Prepare and then fail (or worse, diverge) at Apply.
        public static string Capability(JObject root) { var id=S(root,"capability","").Trim().ToLowerInvariant(); if(id.Length==0) throw new ArgumentException("Missing capability."); return id; }

        /// <summary>Reject sheet/workbook-qualified or named-range addresses:
        /// Worksheet.Range("Other!A1") can retarget a write away from the sheet
        /// named in the confirmed preview.</summary>
        public static string RangeAddress(JObject a, string key = "address")
        {
            string ad=HostGuards.NormalizeNumericText(S(a,key,"").Trim());
            if(ad.Length==0) throw new ArgumentException("Missing "+key+".");
            if(!HostGuards.IsUnqualifiedRangeAddress(ad))
                throw new ArgumentException(key+" must be an unqualified A1-style address on the target sheet (no sheet/workbook qualifier, defined name or multi-area union).");
            return ad;
        }

        /// <summary>Word/PowerPoint ActiveDocument/ActivePresentation THROW a
        /// COMException when nothing is open (unlike Excel ActiveWorkbook,
        /// which returns null), so every "== null" check must go through here.</summary>
        public static Word.Document ActiveWordDocument(Word.Application app)
        {
            try { return app == null || app.Documents.Count == 0 ? null : app.ActiveDocument; }
            catch { return null; }
        }
        public static Ppt.Presentation ActivePresentation(Ppt.Application app)
        {
            try { return app == null || app.Presentations.Count == 0 ? null : app.ActivePresentation; }
            catch { return null; }
        }

        /// <summary>Speaker-notes body placeholder, or null. Iterating
        /// NotesPage.Shapes and touching PlaceholderFormat throws on any
        /// non-placeholder shape the user added to the notes page, and a
        /// missing body must fail honestly instead of silently no-oping.</summary>
        public static Ppt.Shape NotesBodyShape(Ppt.Slide slide)
        {
            if (slide == null) return null;
            try
            {
                var placeholders = slide.NotesPage.Shapes.Placeholders;
                for (int i = 1; i <= placeholders.Count; i++)
                {
                    var shape = placeholders[i];
                    try
                    {
                        if (shape.PlaceholderFormat.Type == Ppt.PpPlaceholderType.ppPlaceholderBody)
                            return shape;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        /// <summary>Concrete preview text for capabilities without a bespoke
        /// detail: show the exact arguments the user is approving (password
        /// redacted) instead of a generic "validated arguments" claim.</summary>
        public static string PreviewDetail(string id, JObject a)
        {
            var shown = a == null ? new JObject() : (JObject)a.DeepClone();
            RedactPreviewSecrets(shown);
            string json = shown.ToString(Newtonsoft.Json.Formatting.None);
            // Show enough that a destructive argument cannot hide behind
            // 600 chars of padding; the dialog scrolls.
            if (json.Length > 2000)
                json = json.Substring(0, 2000) + "…[+" + (json.Length - 2000) + " more chars]";
            return "Execute " + id + " with arguments: " + json;
        }

        // Secret-shaped keys are redacted at any depth and casing: the
        // preview text is journalled/exported, unlike ArgumentsJson
        // which stays local for Apply. (Was: top-level exact "password"
        // only, so "Password" or a nested token leaked into the journal.)
        private static void RedactPreviewSecrets(JToken token)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                foreach (var prop in obj.Properties().ToList())
                {
                    string name = prop.Name.ToLowerInvariant();
                    if (name.Contains("password") || name.Contains("api_key") ||
                        name.Contains("apikey") || name.Contains("token") ||
                        name.Contains("secret"))
                        prop.Value = "(redacted)";
                    else
                        RedactPreviewSecrets(prop.Value);
                }
                return;
            }
            var array = token as JArray;
            if (array != null)
                foreach (var item in array) RedactPreviewSecrets(item);
        }
        public static JObject Args(JObject root)
        {
            // A non-object args ("args":"oops") must not silently
            // become {} -- table.delete would preview and delete with
            // the model's intended targeting discarded.
            var token = root == null ? null : root["args"];
            if (token == null || token.Type == JTokenType.Null)
                return new JObject();
            var obj = token as JObject;
            if (obj == null)
                throw new ArgumentException("args must be an object.");
            return obj;
        }

        /// <summary>Pre-confirmation validation + concrete preview for the
        /// string-carrying capabilities whose target the user must see
        /// (hyperlink url, field code, validation source, conditional
        /// formula). Throws before confirmation on unsafe input; Apply
        /// re-validates. Returns null for other capabilities.</summary>
        public static string SafetyPreviewDetail(string id, JObject a)
        {
            switch (id)
            {
                case "hyperlink.add":
                    return "Add hyperlink to: " +
                        OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(CapabilityArgs.S(a, "url", ""));
                case "field.insert":
                    return "Insert Word field: " +
                        OMNIX.Core.Security.OfficeWriteSafety.ValidateWordFieldCode(CapabilityArgs.S(a, "code", ""));
                case "validation.list":
                    return "Apply drop-down list validation from: " +
                        OMNIX.Core.Security.OfficeWriteSafety.ValidateValidationListSource(CapabilityArgs.S(a, "source", ""));
                case "conditional.formula":
                    return "Apply conditional formatting with formula: " +
                        OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(CapabilityArgs.S(a, "formula", ""));
                case "range.find_replace":
                    OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFindReplace(
                        CapabilityArgs.S(a, "find", ""), CapabilityArgs.S(a, "replace", ""));
                    return null;
                case "text.find_replace":
                    OMNIX.Core.Security.OfficeWriteSafety.ValidateWordFindReplace(
                        CapabilityArgs.S(a, "find", ""), CapabilityArgs.S(a, "replace", ""));
                    return null;
                case "page.header_footer":
                    OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelHeaderFooterText(CapabilityArgs.S(a, "header", ""));
                    OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelHeaderFooterText(CapabilityArgs.S(a, "footer", ""));
                    return null;
                // Refresh/update capabilities re-evaluate whatever external
                // links, fields or connections the document already
                // carries; the preview must say so before approval.
                case "fields.update":
                    return "Update ALL fields in the document. Warning: fields already in this document that read external files/connections (INCLUDETEXT, LINK, DDE) will fetch/update when Word recalculates them.";
                case "toc.update":
                    return "Update all tables of contents (recalculates their fields).";
                case "pivot.refresh":
                    return "Refresh this pivot table from its existing source. Warning: if its source is an external connection/file, Excel will contact it.";
                case "workbook.calculate_full":
                    return "Force full recalculation. Warning: existing external-workbook links and web functions in this workbook will re-evaluate/contact their sources.";
                case "worksheet.calculate":
                    return "Recalculate this worksheet. Warning: existing external-workbook links and web functions on it will re-evaluate/contact their sources.";
                default:
                    return null;
            }
        }
    }

    public static class ExcelCapabilityEngine
    {
        public static WritePreview Prepare(Excel.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root); var a=CapabilityArgs.Args(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.Excel,id)) throw new ArgumentException("Unsupported Excel capability: "+id);
            var wb=app.ActiveWorkbook; if(wb==null) throw new InvalidOperationException("No active workbook.");
            // Reject bad feature arguments before the user is asked to
            // confirm, not only at Apply (catalog ids validate inside
            // DescribePreview below).
            ExcelCapabilityPlan.ValidateFeatureArgs(id,a);
            string target=CapabilityArgs.S(a,"sheet", app.ActiveSheet is Excel.Worksheet ? ((Excel.Worksheet)app.ActiveSheet).Name : "");
            string detail=CapabilityArgs.SafetyPreviewDetail(id,a) ?? OfficeCapabilityExcel.DescribePreview(id,a) ?? OfficeCapabilityMedia.DescribePreview(HostType.Excel,id,a);
            string afterDetail = detail ?? CapabilityArgs.PreviewDetail(id, a);
            string beforeText = "Current workbook: " + wb.Name + (target.Length > 0 ? "; target sheet: " + target : "");
            return new WritePreview{ToolName=ToolNames.ExecuteOfficeCapability,Title="Excel capability — "+id,
                TitleFa=CapabilityPreviewText.TitleFa("Excel", id),
                SummaryEn="Run Excel capability " + id, SummaryFa=CapabilityPreviewText.SummaryFa("Excel", id),
                DetailsEn=CapabilityPreviewText.DetailsEn(beforeText, afterDetail),
                DetailsFa=CapabilityPreviewText.DetailsFa("کتاب کار کنونی: " + wb.Name + (target.Length > 0 ? "؛ کاربرگ هدف: " + target : ""), afterDetail),
                Before=beforeText,After=afterDetail,ArgumentsJson=json};
        }

        public static void Apply(Excel.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root); var a=CapabilityArgs.Args(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.Excel,id)) throw new ArgumentException("Unsupported Excel capability: "+id);
            var wb=app.ActiveWorkbook; if(wb==null) throw new InvalidOperationException("No active workbook.");
            ExcelCapabilityPlan.ValidateFeatureArgs(id,a);
            Excel.Worksheet ws=null;
            Func<Excel.Worksheet> sheet=()=> {
                if(ws!=null) return ws; string n=CapabilityArgs.S(a,"sheet","").Trim();
                ws=string.IsNullOrWhiteSpace(n)?app.ActiveSheet as Excel.Worksheet:wb.Worksheets[n] as Excel.Worksheet;
                if(ws==null) throw new InvalidOperationException("Worksheet not found."); return ws; };
            Func<Excel.Range> range=()=> { string ad=CapabilityArgs.RangeAddress(a); var r=sheet().Range[ad]; if(r.Areas.Count!=1) throw new ArgumentException("Use one contiguous range."); if(Convert.ToInt64(r.Cells.CountLarge)>10000) throw new ArgumentException("Range exceeds 10,000-cell capability limit."); return r; };

            switch(id)
            {
                case "worksheet.add": {
                    string name=CapabilityArgs.S(a,"name","Sheet").Trim(); if(!HostGuards.IsValidWorksheetName(name)) throw new ArgumentException("Invalid worksheet name.");
                    foreach(Excel.Worksheet s in wb.Worksheets) if(string.Equals(s.Name,name,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Worksheet already exists.");
                    var n=(Excel.Worksheet)wb.Worksheets.Add(After:wb.Sheets[wb.Sheets.Count]);
                    try { n.Name=name; }
                    catch { bool alerts=app.DisplayAlerts; try{app.DisplayAlerts=false;n.Delete();}catch{} finally{app.DisplayAlerts=alerts;} throw; }
                    if(!string.Equals(n.Name,name,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("worksheet.add read-back verification failed.");
                    try{n.Activate();}catch{} break; }
                case "worksheet.rename": { string nn=CapabilityArgs.S(a,"newName","").Trim(); if(!HostGuards.IsValidWorksheetName(nn)) throw new ArgumentException("Invalid worksheet name."); var ws0=sheet(); foreach(Excel.Worksheet s in wb.Worksheets) if(!string.Equals(s.Name,ws0.Name,StringComparison.OrdinalIgnoreCase)&&string.Equals(s.Name,nn,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Worksheet already exists."); ws0.Name=nn; if(!string.Equals(ws0.Name,nn,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("worksheet.rename read-back verification failed."); break; }
                case "worksheet.move": { var ws0=sheet(); int target=CapabilityArgs.I(a,"index",1,1,wb.Sheets.Count); int before=HostGuards.WorksheetMoveBeforeIndex(ws0.Index,target,wb.Sheets.Count); if(before>0) ws0.Move(Before:wb.Sheets[before]); else if(before==0) ws0.Move(After:wb.Sheets[wb.Sheets.Count]); if(ws0.Index!=target) throw new InvalidOperationException("worksheet.move read-back verification failed."); break; }
                case "worksheet.visibility": { string state=CapabilityArgs.S(a,"state","visible").Trim().ToLowerInvariant(); var ws0=sheet(); if(state!="visible"){ int visible=0; foreach(Excel.Worksheet s in wb.Worksheets) if(s.Visible==Excel.XlSheetVisibility.xlSheetVisible) visible++; if(ws0.Visible==Excel.XlSheetVisibility.xlSheetVisible&&visible<=1) throw new InvalidOperationException("Cannot hide the last visible worksheet; make another sheet visible first."); } ws0.Visible=state=="visible"?Excel.XlSheetVisibility.xlSheetVisible:state=="hidden"?Excel.XlSheetVisibility.xlSheetHidden:state=="veryhidden"?Excel.XlSheetVisibility.xlSheetVeryHidden:throw new ArgumentException("state must be visible, hidden, or veryHidden."); break; }
                case "worksheet.tab_color": { int ole=CapabilityArgs.ColorOle(CapabilityArgs.S(a,"color","").Trim()); sheet().Tab.Color=ole; if(Convert.ToInt32(sheet().Tab.Color)!=ole) throw new InvalidOperationException("worksheet.tab_color read-back verification failed."); break; }
                case "sheet.heading": {
                    var r=range(); string text=CapabilityArgs.S(a,"text","");
                    if(text.Length==0 || text.Length>200 || r.Rows.Count>3 || r.Columns.Count>24)
                        throw new ArgumentException("Heading requires text up to 200 characters and a range of at most 3 rows by 24 columns.");
                    foreach(Excel.Range cell in r.Cells)
                        if(cell.Value2!=null || Convert.ToBoolean(cell.HasFormula))
                            throw new InvalidOperationException("Heading target is not empty. Choose empty rows above the table; do not overwrite data.");
                    r.Merge(); r.NumberFormat="@"; r.Value2=text; r.Font.Bold=true; r.Font.Size=18;
                    r.HorizontalAlignment=Excel.XlHAlign.xlHAlignCenter;
                    r.VerticalAlignment=Excel.XlVAlign.xlVAlignCenter;
                    r.RowHeight=32; r.Borders.LineStyle=Excel.XlLineStyle.xlContinuous;
                    if(Convert.ToString(((Excel.Range)r.Cells[1,1]).Value2)!=text ||
                       Convert.ToBoolean(((Excel.Range)r.Cells[1,1]).HasFormula))
                        throw new InvalidOperationException("Heading read-back verification failed.");
                    break;
                }
                case "range.clear_contents": range().ClearContents(); break;
                case "range.clear_formats": range().ClearFormats(); break;
                case "range.insert_rows": range().EntireRow.Insert(Excel.XlInsertShiftDirection.xlShiftDown); break;
                case "range.delete_rows": range().EntireRow.Delete(); break;
                case "range.insert_columns": range().EntireColumn.Insert(Excel.XlInsertShiftDirection.xlShiftToRight); break;
                case "range.delete_columns": range().EntireColumn.Delete(); break;
                case "range.merge": range().Merge(); break;
                case "range.unmerge": range().UnMerge(); break;
                case "range.autofit": { var r=range(); if(CapabilityArgs.B(a,"rows",true)) r.Rows.AutoFit(); if(CapabilityArgs.B(a,"columns",true)) r.Columns.AutoFit(); break; }
                case "range.column_width": range().EntireColumn.ColumnWidth=CapabilityArgs.D(a,"width",10,0.1,255); break;
                case "range.row_height": range().EntireRow.RowHeight=CapabilityArgs.D(a,"height",15,0.1,409); break;
                case "range.hide_rows": range().EntireRow.Hidden=CapabilityArgs.B(a,"hidden",true); break;
                case "range.hide_columns": range().EntireColumn.Hidden=CapabilityArgs.B(a,"hidden",true); break;
                case "range.find_replace": {
                    var r=range(); string find=CapabilityArgs.S(a,"find",""); string replace=CapabilityArgs.S(a,"replace","");
                    if(find.Length==0) throw new ArgumentException("find must not be empty.");
                    OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFindReplace(find,replace);
                    // Validating the replacement alone is not enough: deleting
                    // a prefix ("x=WEBSERVICE(…)" replace "x" with "") or
                    // joining fragments can leave a text cell holding a live
                    // formula Excel re-parses on edit. Snapshot the range,
                    // replace, then refuse (with exact rollback) if any
                    // non-formula cell became a formula or any changed
                    // formula no longer passes ValidateExcelFormula.
                    var snapshots=new List<ExcelLiteralCellWrite.Snapshot>();
                    foreach(Excel.Range cell in r.Cells) snapshots.Add(ExcelLiteralCellWrite.Capture(cell));
                    try
                    {
                        r.Replace(find,replace,Excel.XlLookAt.xlPart,Excel.XlSearchOrder.xlByRows,CapabilityArgs.B(a,"matchCase",false));
                        foreach(var snapshot in snapshots)
                        {
                            bool nowFormula=Convert.ToBoolean(snapshot.Cell.HasFormula);
                            if(nowFormula && !snapshot.HasFormula)
                                throw new InvalidOperationException("range.find_replace would turn a text cell into a live formula; refused and rolled back. Use the validated formula path to insert formulas.");
                            if(nowFormula && snapshot.HasFormula &&
                               !string.Equals(Convert.ToString(snapshot.Cell.Formula),snapshot.Formula,StringComparison.Ordinal))
                                OMNIX.Core.Security.OfficeWriteSafety.ValidateExcelFormula(Convert.ToString(snapshot.Cell.Formula));
                        }
                    }
                    catch(Exception ex)
                    {
                        var changed=snapshots.Where(ExcelLiteralCellWrite.Changed).ToList();
                        bool rolledBack=ExcelLiteralCellWrite.Restore(changed);
                        if(!rolledBack)
                            throw new InvalidOperationException("range.find_replace failed ("+ex.Message+") and rollback was incomplete — inspect the range before retrying.",ex);
                        throw;
                    }
                    break; }
                case "range.remove_duplicates": { var ar=a["columns"] as JArray; if(ar==null||ar.Count==0) throw new ArgumentException("columns is required."); var rr=range(); object[] cols=ar.Select(t=>{int c; if(!HostGuards.TryParseIntArg(t.ToString(),out c)||c<1||c>rr.Columns.Count) throw new ArgumentException("columns must be one-based indices inside the range."); return (object)c;}).ToArray(); rr.RemoveDuplicates(cols,CapabilityArgs.B(a,"hasHeader",true)?Excel.XlYesNoGuess.xlYes:Excel.XlYesNoGuess.xlNo); break; }
                case "validation.list": { var r=range(); string src=OMNIX.Core.Security.OfficeWriteSafety.ValidateValidationListSource(CapabilityArgs.S(a,"source","")); OfficeCapabilityExcel.ReplaceValidation(r, () => { r.Validation.Add(Excel.XlDVType.xlValidateList,Excel.XlDVAlertStyle.xlValidAlertStop,Excel.XlFormatConditionOperator.xlBetween,src); r.Validation.IgnoreBlank=true; r.Validation.InCellDropdown=true; }); if((Excel.XlDVType)r.Validation.Type!=Excel.XlDVType.xlValidateList) throw new InvalidOperationException("validation.list read-back verification failed."); break; }
                case "validation.clear": { var r=range(); r.Validation.Delete(); if((Excel.XlDVType)r.Validation.Type!=Excel.XlDVType.xlValidateInputOnly) throw new InvalidOperationException("validation.clear read-back verification failed."); break; }
                case "filter.apply": { var r=range(); int field=CapabilityArgs.I(a,"field",1,1,r.Columns.Count); string criteria=CapabilityArgs.S(a,"criteria",""); if(criteria.Trim().Length==0) throw new ArgumentException("filter.apply requires a criteria."); r.AutoFilter(field,criteria); var s=sheet(); bool on=false; try{ on=s.AutoFilter!=null&&s.AutoFilter.Filters[field].On; }catch{ on=s.FilterMode; } if(!on) throw new InvalidOperationException("filter.apply read-back verification failed; the filter may not have applied."); break; }
                case "filter.clear": { var s=sheet(); if(s.FilterMode) s.ShowAllData(); if(s.FilterMode) throw new InvalidOperationException("filter.clear read-back verification failed."); break; }
                case "sort.range": { var r=range(); int key=CapabilityArgs.I(a,"keyColumn",1,1,r.Columns.Count); bool descending=CapabilityArgs.B(a,"descending",false); bool hasHeader=CapabilityArgs.B(a,"hasHeader",true); var keyRange=(Excel.Range)r.Columns[key]; r.Sort(keyRange,descending?Excel.XlSortOrder.xlDescending:Excel.XlSortOrder.xlAscending,Type.Missing,Type.Missing,Excel.XlSortOrder.xlAscending,Type.Missing,Excel.XlSortOrder.xlAscending,hasHeader?Excel.XlYesNoGuess.xlYes:Excel.XlYesNoGuess.xlNo); var keyValues=new System.Collections.Generic.List<object>(); for(int row=hasHeader?2:1;row<=r.Rows.Count;row++) keyValues.Add(((Excel.Range)r.Cells[row,key]).Value2); if(!ExcelCapabilityPlan.SortOrderOk(keyValues.ToArray(),descending)) throw new InvalidOperationException("sort.range read-back verification failed; the key column is not in order."); break; }
                case "window.freeze_panes": { var r=range(); if(r.Row==1&&r.Column==1) throw new ArgumentException("Freeze panes target must be below row 1 or right of column A."); sheet().Activate(); if(app.ActiveWindow==null) throw new InvalidOperationException("No Excel window is active."); app.Goto(r,true); app.ActiveWindow.FreezePanes=false; app.ActiveWindow.SplitRow=r.Row-1; app.ActiveWindow.SplitColumn=r.Column-1; app.ActiveWindow.FreezePanes=true; if(!app.ActiveWindow.FreezePanes||app.ActiveWindow.SplitRow!=r.Row-1||app.ActiveWindow.SplitColumn!=r.Column-1) throw new InvalidOperationException("window.freeze_panes read-back verification failed."); break; }
                case "window.unfreeze_panes": sheet().Activate(); if(app.ActiveWindow==null) throw new InvalidOperationException("No Excel window is active."); app.ActiveWindow.FreezePanes=false; app.ActiveWindow.SplitRow=0; app.ActiveWindow.SplitColumn=0; if(app.ActiveWindow.FreezePanes) throw new InvalidOperationException("window.unfreeze_panes read-back verification failed."); break;
                case "name.define": { string n=CapabilityArgs.S(a,"name","").Trim(); if(!ExcelCapabilityPlan.IsDefinedName(n)) throw new ArgumentException("Invalid defined name (letter/underscore/backslash first, then letters/digits/period/underscore, max 255, not a cell address like A1/R1C1, not C or R, not a reserved print/filter name)."); wb.Names.Add(n,range()); bool found=false; foreach(Excel.Name existing in wb.Names) if(string.Equals(existing.Name,n,StringComparison.OrdinalIgnoreCase)) found=true; if(!found) throw new InvalidOperationException("name.define read-back verification failed."); break; }
                case "name.delete": { string n=CapabilityArgs.S(a,"name","").Trim(); if(n.Length==0) throw new ArgumentException("name is required."); Excel.Name target=null; try{ target=wb.Names.Item(n); }catch(System.Runtime.InteropServices.COMException){ throw new InvalidOperationException("Defined name not found: "+n); } target.Delete(); foreach(Excel.Name existing in wb.Names) if(string.Equals(existing.Name,n,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("name.delete read-back verification failed."); break; }
                case "hyperlink.add": { var r=range(); string text=CapabilityArgs.S(a,"text","");
                    // TextToDisplay lands in the anchor cell: a formula-shaped
                    // display text must stay literal text, never a formula.
                    if(text.Length>0 && OMNIX.Core.Security.OfficeWriteSafety.IsFormulaLikeCellText(text))
                        r.NumberFormat="@";
                    sheet().Hyperlinks.Add(r,OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(CapabilityArgs.S(a,"url","")),Type.Missing,Type.Missing,text.Length>0?text:r.Text);
                    if(text.Length>0 && Convert.ToBoolean(((Excel.Range)r.Cells[1,1]).HasFormula))
                        throw new InvalidOperationException("hyperlink.add display text became a formula; inspect the cell before retrying.");
                    if(r.Hyperlinks.Count<1) throw new InvalidOperationException("hyperlink.add read-back verification failed."); break; }
                case "note.add": { var r=range(); if(Convert.ToInt64(r.Cells.CountLarge)!=1) throw new ArgumentException("note.add requires one cell."); string text=CapabilityArgs.S(a,"text",""); if(text.Trim().Length==0) throw new ArgumentException("note.add requires text."); try{if(r.Comment!=null)r.Comment.Delete();}catch{} r.AddComment(text); if(r.Comment==null) throw new InvalidOperationException("note.add read-back verification failed."); break; }
                case "note.delete": { var r=range(); if(Convert.ToInt64(r.Cells.CountLarge)!=1) throw new ArgumentException("note.delete requires one cell."); if(r.Comment!=null)r.Comment.Delete(); if(r.Comment!=null) throw new InvalidOperationException("note.delete read-back verification failed."); break; }
                case "table.create": { var r=range(); string n=CapabilityArgs.S(a,"name","").Trim(); string style=CapabilityArgs.S(a,"style","TableStyleMedium2").Trim(); if(n.Length>0){ if(!ExcelCapabilityPlan.IsDefinedName(n)) throw new ArgumentException("Invalid table name."); foreach(Excel.Worksheet s2 in wb.Worksheets) foreach(Excel.ListObject lo in s2.ListObjects) if(string.Equals(lo.Name,n,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("A table named '"+n+"' already exists."); foreach(Excel.Name existing in wb.Names) if(string.Equals(existing.Name,n,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("A defined name '"+n+"' already exists; table names share the defined-name namespace."); } var t=sheet().ListObjects.Add(Excel.XlListObjectSourceType.xlSrcRange,r,Type.Missing,Excel.XlYesNoGuess.xlYes,Type.Missing); try{ if(n.Length>0)t.Name=n; t.TableStyle=style; }catch{ try{t.Unlist();}catch{} throw; } if(n.Length>0&&!string.Equals(t.Name,n,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("table.create read-back verification failed."); break; }
                case "table.delete": { string n=CapabilityArgs.S(a,"name","").Trim(); if(n.Length==0) throw new ArgumentException("name is required."); Excel.ListObject t=null; try{ t=sheet().ListObjects[n]; }catch(System.Runtime.InteropServices.COMException){ throw new InvalidOperationException("Table not found on this sheet: "+n); } if(CapabilityArgs.B(a,"deleteData",false)) t.Delete(); else t.Unlist(); foreach(Excel.ListObject existing in sheet().ListObjects) if(string.Equals(existing.Name,n,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("table.delete read-back verification failed."); break; }
                case "chart.create": { var r=range(); string type=CapabilityArgs.S(a,"type","column").Trim().ToLowerInvariant(); if(type!="column"&&type!="bar"&&type!="line"&&type!="pie") throw new ArgumentException("type must be column, bar, line or pie."); var chartObjects=(Excel.ChartObjects)sheet().ChartObjects(); string chartName=CapabilityArgs.S(a,"name","").Trim(); if(chartName.Length==0){ int suffix=chartObjects.Count+1; chartName="Chart"+suffix; while(true){ bool taken=false; foreach(Excel.ChartObject existing in chartObjects) if(string.Equals(existing.Name,chartName,StringComparison.OrdinalIgnoreCase)) taken=true; if(!taken) break; chartName="Chart"+(++suffix); } } foreach(Excel.ChartObject existing in chartObjects) if(string.Equals(existing.Name,chartName,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("A chart named '"+chartName+"' already exists on this sheet."); double chartLeft=Convert.ToDouble(r.Left)+Convert.ToDouble(r.Width)+20d; double chartTop=Convert.ToDouble(r.Top); var co=(Excel.ChartObject)chartObjects.Add(chartLeft,chartTop,420d,260d); try{ co.Name=chartName; co.Chart.SetSourceData(r); co.Chart.ChartType=type=="line"?Excel.XlChartType.xlLine:type=="pie"?Excel.XlChartType.xlPie:type=="bar"?Excel.XlChartType.xlBarClustered:Excel.XlChartType.xlColumnClustered; string title=CapabilityArgs.S(a,"title",""); if(title.Length>0){co.Chart.HasTitle=true;co.Chart.ChartTitle.Text=title;} }catch{ try{co.Delete();}catch{} throw; } if(!string.Equals(co.Name,chartName,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("chart.create read-back verification failed."); try{co.Activate();}catch{} break; }
                case "chart.delete": { string n=CapabilityArgs.S(a,"name","").Trim(); if(n.Length==0) throw new ArgumentException("name is required."); Excel.ChartObject co=null; try{ co=(Excel.ChartObject)sheet().ChartObjects(n); }catch(System.Runtime.InteropServices.COMException){ throw new InvalidOperationException("Chart not found on this sheet: "+n); } co.Delete(); foreach(Excel.ChartObject existing in (Excel.ChartObjects)sheet().ChartObjects()) if(string.Equals(existing.Name,n,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("chart.delete read-back verification failed."); break; }
                case "chart.title": { string n=CapabilityArgs.S(a,"name","").Trim(); if(n.Length==0) throw new ArgumentException("name is required."); Excel.Chart ch=null; try{ ch=((Excel.ChartObject)sheet().ChartObjects(n)).Chart; }catch(System.Runtime.InteropServices.COMException){ throw new InvalidOperationException("Chart not found on this sheet: "+n); } string title=CapabilityArgs.S(a,"title",""); ch.HasTitle=true; ch.ChartTitle.Text=title; if(!string.Equals(ch.ChartTitle.Text,title,StringComparison.Ordinal)) throw new InvalidOperationException("chart.title read-back verification failed."); break; }
                case "page.orientation": { string o=CapabilityArgs.S(a,"orientation","portrait").Trim().ToLowerInvariant(); if(o!="portrait"&&o!="landscape") throw new ArgumentException("orientation must be portrait or landscape."); var setup=sheet().PageSetup; var expected=o=="landscape"?Excel.XlPageOrientation.xlLandscape:Excel.XlPageOrientation.xlPortrait; PageSetupGuard.Execute("execute_office_capability","page_setup",sheet().Name,"unknown",id,true,new[]{new PageSetupSpec("Orientation",PageSetupValue.Enum,expected,()=>setup.Orientation,v=>setup.Orientation=(Excel.XlPageOrientation)v)}); break; }
                case "page.fit": { int wide=CapabilityArgs.I(a,"pagesWide",1,1,100); int tall=CapabilityArgs.I(a,"pagesTall",0,0,100); var setup=sheet().PageSetup; PageSetupGuard.Execute("execute_office_capability","page_setup",sheet().Name,"unknown",id,true,new[]{new PageSetupSpec("Zoom",PageSetupValue.Bool,false,()=>setup.Zoom,v=>setup.Zoom=v),new PageSetupSpec("FitToPagesWide",PageSetupValue.Int,wide,()=>setup.FitToPagesWide,v=>setup.FitToPagesWide=Convert.ToInt32(v)),new PageSetupSpec("FitToPagesTall",PageSetupValue.Int,tall,()=>setup.FitToPagesTall,v=>setup.FitToPagesTall=Convert.ToInt32(v))}); break; }
                case "print_area.set": { var setup=sheet().PageSetup; string address=range().Address; PageSetupGuard.Execute("execute_office_capability","page_setup",sheet().Name,address,id,true,new[]{new PageSetupSpec("PrintArea",PageSetupValue.Range,address,()=>setup.PrintArea,v=>setup.PrintArea=Convert.ToString(v))}); break; }
                case "print_area.clear": { var setup=sheet().PageSetup; PageSetupGuard.Execute("execute_office_capability","page_setup",sheet().Name,"unknown",id,true,new[]{new PageSetupSpec("PrintArea",PageSetupValue.Range,"",()=>setup.PrintArea,v=>setup.PrintArea=Convert.ToString(v))}); break; }
                default: if (OfficeCapabilityExtensions.TryApplyExcel(app,id,a)) break; throw new ArgumentException("Unsupported Excel capability: "+id);
            }
        }

    }


    /// <summary>COM readers shared by the Word adapter (review list in the
    /// document map) and the capability previews below, so the list the
    /// model reads and the list in the approval preview are the same.</summary>
    internal static class WordReviewCom
    {
        public static string StoryName(Word.WdStoryType type)
        {
            switch (type)
            {
                case Word.WdStoryType.wdMainTextStory: return "main";
                case Word.WdStoryType.wdFootnotesStory: return "footnotes";
                case Word.WdStoryType.wdEndnotesStory: return "endnotes";
                case Word.WdStoryType.wdCommentsStory: return "comments";
                case Word.WdStoryType.wdTextFrameStory: return "textframes";
                case Word.WdStoryType.wdPrimaryHeaderStory: return "primaryheader";
                case Word.WdStoryType.wdPrimaryFooterStory: return "primaryfooter";
                case Word.WdStoryType.wdFirstPageHeaderStory: return "firstpageheader";
                case Word.WdStoryType.wdFirstPageFooterStory: return "firstpagefooter";
                case Word.WdStoryType.wdEvenPagesHeaderStory: return "evenheader";
                case Word.WdStoryType.wdEvenPagesFooterStory: return "evenfooter";
                default: return null;
            }
        }

        /// <summary>First <paramref name="cap"/> revisions as pure data.
        /// Each revision is read defensively: property/style revisions can
        /// throw on Range.Text, and one bad revision must not lose the list.</summary>
        public static List<WordRevisionInfo> ReadRevisions(Word.Revisions revisions, int cap)
        {
            var list = new List<WordRevisionInfo>();
            if (revisions == null) return list;
            int total;
            try { total = revisions.Count; } catch { return list; }
            for (int i = 1; i <= Math.Min(total, cap); i++)
            {
                var info = new WordRevisionInfo { Index = i, Type = "type-?" };
                try
                {
                    var revision = revisions[i];
                    try { info.Type = WordReview.TypeName((int)revision.Type); } catch { }
                    try { info.Author = revision.Author; } catch { }
                    try
                    {
                        info.DateText = revision.Date.ToString(
                            "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    }
                    catch { }
                    try
                    {
                        var range = revision.Range;
                        info.Start = range.Start;
                        info.End = range.End;
                        try { info.Story = StoryName(range.StoryType); } catch { }
                        // Bound before materializing: a deleted chapter is
                        // one revision with a huge range.
                        var bounded = range.Duplicate;
                        if (bounded.End > bounded.Start + 400)
                            bounded.End = bounded.Start + 400;
                        info.Text = bounded.Text ?? "";
                    }
                    catch { }
                }
                catch { }
                list.Add(info);
            }
            return list;
        }

        /// <summary>One revision by 1-based index as pure data, or null
        /// when out of range. Same defensive reads as ReadRevisions.</summary>
        public static WordRevisionInfo ReadRevisionAt(Word.Revisions revisions, int index)
        {
            if (revisions == null || index < 1) return null;
            int total;
            try { total = revisions.Count; } catch { return null; }
            if (index > total) return null;
            var info = new WordRevisionInfo { Index = index, Type = "type-?" };
            try
            {
                var revision = revisions[index];
                try { info.Type = WordReview.TypeName((int)revision.Type); } catch { }
                try { info.Author = revision.Author; } catch { }
                try
                {
                    info.DateText = revision.Date.ToString(
                        "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                }
                catch { }
                try
                {
                    var range = revision.Range;
                    info.Start = range.Start;
                    info.End = range.End;
                    try { info.Story = StoryName(range.StoryType); } catch { }
                    var bounded = range.Duplicate;
                    if (bounded.End > bounded.Start + 400)
                        bounded.End = bounded.Start + 400;
                    info.Text = bounded.Text ?? "";
                }
                catch { }
            }
            catch { return null; }
            return info;
        }

        /// <summary>Accept/reject exactly one revision, guarded by the
        /// review-list identity key. Throws (deciding nothing) when the
        /// index is out of range or the revision at that index is no
        /// longer the one the user/model saw. Shared by the
        /// review.accept_one/reject_one capabilities and the pane review
        /// list, so both paths enforce the same guard.</summary>
        public static void DecideRevision(
            Word.Document doc, int index, string expectedKey, bool accept)
        {
            if (doc == null) throw new InvalidOperationException("No active Word document.");
            int total = doc.Revisions.Count;
            var info = ReadRevisionAt(doc.Revisions, index);
            if (info == null)
                throw new ArgumentException(
                    "index " + index + " is out of range: the document has " +
                    total + " revision(s). Re-read the review list first.");
            if (!WordReview.MatchesKey(info, expectedKey))
                throw new ArgumentException(
                    "Revision #" + index + " changed since the review list " +
                    "was read (key mismatch); nothing was decided. " +
                    "Re-read the review list and try again.");
            var revision = doc.Revisions[index];
            if (accept) revision.Accept(); else revision.Reject();
        }

        public static Word.HeaderFooter HeaderFooter(
            Word.Document doc, int sectionIndex, string story)
        {
            if (doc == null || sectionIndex < 1 || sectionIndex > doc.Sections.Count)
                return null;
            var section = doc.Sections[sectionIndex];
            switch (story)
            {
                case "primaryheader":
                    return section.Headers[Word.WdHeaderFooterIndex.wdHeaderFooterPrimary];
                case "primaryfooter":
                    return section.Footers[Word.WdHeaderFooterIndex.wdHeaderFooterPrimary];
                case "firstpageheader":
                    return section.Headers[Word.WdHeaderFooterIndex.wdHeaderFooterFirstPage];
                case "firstpagefooter":
                    return section.Footers[Word.WdHeaderFooterIndex.wdHeaderFooterFirstPage];
                case "evenheader":
                    return section.Headers[Word.WdHeaderFooterIndex.wdHeaderFooterEvenPages];
                case "evenfooter":
                    return section.Footers[Word.WdHeaderFooterIndex.wdHeaderFooterEvenPages];
                default: return null;
            }
        }

        /// <summary>Header/footer range text without the implicit final
        /// paragraph mark Word always appends, so before/after compare
        /// against the text argument the user approved.</summary>
        public static string TrimStoryText(string text)
        {
            return (text ?? "").TrimEnd('\r', '\a');
        }

        /// <summary>Why a header/footer cannot be journal-reverted as plain
        /// text, or null when it can. Fields (page numbers), shapes and
        /// tables would be destroyed by restoring Range.Text, and tracked
        /// revisions make the before-text ambiguous.</summary>
        public static string HeaderFooterSnapshotBlocker(
            Word.Document doc, Word.Range range, string before, string after)
        {
            try
            {
                if (doc.TrackRevisions || range.Revisions.Count > 0)
                    return "tracked changes are present";
                if (range.Fields.Count > 0) return "it contains a field (e.g. page number)";
                if (range.InlineShapes.Count > 0) return "it contains a picture/shape";
                if (range.Tables.Count > 0) return "it contains a table";
            }
            catch { return "its contents could not be inspected"; }
            if ((before ?? "").Length > 20000 || (after ?? "").Length > 20000)
                return "the text exceeds the journal snapshot cap";
            return null;
        }
    }

    public static class WordCapabilityEngine
    {
        public static WritePreview Prepare(Word.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.Word,id)) throw new ArgumentException("Unsupported Word capability: "+id);
            string detail=CapabilityArgs.SafetyPreviewDetail(id,CapabilityArgs.Args(root)) ?? OfficeCapabilityMedia.DescribePreview(HostType.Word,id,CapabilityArgs.Args(root));
            var doc=CapabilityArgs.ActiveWordDocument(app); if(doc==null) throw new InvalidOperationException("No active Word document.");
            if(id=="paragraph.write")
            {
                var args=CapabilityArgs.Args(root); WordParagraphWriter.Prepare(doc,args);
                string text=(string)args["text"];
                return new WritePreview { ToolName=ToolNames.ExecuteOfficeCapability, Title="Word — paragraph "+(int)args["paragraph"],
                    TitleFa="Word — پاراگراف "+Localization.BidiText.LocalizeDigits(((int)args["paragraph"]).ToString(), true),
                    SummaryEn="Write paragraph " + (int)args["paragraph"] + " in Word",
                    SummaryFa="نوشتن پاراگراف "+Localization.BidiText.LocalizeDigits(((int)args["paragraph"]).ToString(), true)+" در Word",
                    DetailsEn="Before: guarded paragraph target in "+doc.Name+"; inspected expectedBefore must match or the requested text must already exist.\nAfter — exact changes: "+(string)args["role"]+": "+(text.Length>160?text.Substring(0,160)+"…":text),
                    DetailsFa="قبل: هدف پاراگراف محافظت‌شده در "+doc.Name+"؛ متن مورد انتظار بررسی‌شده باید یکی باشد یا متن خواسته‌شده از پیش موجود باشد.\nبعد — تغییرات دقیق: "+(string)args["role"]+": "+(text.Length>160?text.Substring(0,160)+"…":text),
                    Before="Guarded paragraph target in "+doc.Name+"; inspected expectedBefore must match or the requested text must already exist.",
                    After=(string)args["role"]+": "+(text.Length>160?text.Substring(0,160)+"…":text), ArgumentsJson=json };
            }
            // Lane arguments validate before confirmation even when the
            // shared header/footer preview renders the approval text.
            if (WordLane.IsLaneCapability(id)) WordLane.PreviewText(id, CapabilityArgs.Args(root));
            var reviewPreview = ReviewPreview(app, doc, id, CapabilityArgs.Args(root), json);
            if (reviewPreview != null) return reviewPreview;
            string lanePreview = OfficeCapabilityWordLane.DescribePreview(app, doc, id, CapabilityArgs.Args(root));
            if (lanePreview != null)
                return new WritePreview{ToolName=ToolNames.ExecuteOfficeCapability,Title="Word capability — "+id,
                    TitleFa=CapabilityPreviewText.TitleFa("Word", id),
                    SummaryEn="Run Word capability " + id, SummaryFa=CapabilityPreviewText.SummaryFa("Word", id),
                    DetailsEn=CapabilityPreviewText.DetailsEn("Document: "+doc.Name+"; selection="+app.Selection.Start+"-"+app.Selection.End, lanePreview),
                    DetailsFa=CapabilityPreviewText.DetailsFa("سند: "+doc.Name+"؛ انتخاب="+app.Selection.Start+"-"+app.Selection.End, lanePreview),
                    Before="Document: "+doc.Name+"; selection="+app.Selection.Start+"-"+app.Selection.End,After=lanePreview,ArgumentsJson=json};
            string wordAfter = detail ?? CapabilityArgs.PreviewDetail(id, CapabilityArgs.Args(root));
            return new WritePreview{ToolName=ToolNames.ExecuteOfficeCapability,Title="Word capability — "+id,
                TitleFa=CapabilityPreviewText.TitleFa("Word", id),
                SummaryEn="Run Word capability " + id, SummaryFa=CapabilityPreviewText.SummaryFa("Word", id),
                DetailsEn=CapabilityPreviewText.DetailsEn("Document: "+doc.Name+"; selection="+app.Selection.Start+"-"+app.Selection.End, wordAfter),
                DetailsFa=CapabilityPreviewText.DetailsFa("سند: "+doc.Name+"؛ انتخاب="+app.Selection.Start+"-"+app.Selection.End, wordAfter),
                Before="Document: "+doc.Name+"; selection="+app.Selection.Start+"-"+app.Selection.End,After=wordAfter,ArgumentsJson=json};
        }

        /// <summary>Concrete approval previews for the document-wide Word
        /// writes that used to preview as "Document: name; selection=x-y":
        /// find/replace shows the simulated match count, header/footer
        /// shows the current text it would replace, and accept/reject
        /// lists the tracked changes it would consume. Returns null for
        /// other capabilities. Throws before confirmation on an empty or
        /// over-long find, which Apply would otherwise no-op or error on
        /// after approval.</summary>
        private static WritePreview ReviewPreview(
            Word.Application app, Word.Document doc, string id, JObject a, string json)
        {
            string story = WordReview.HeaderFooterStory(id);
            if (story != null)
            {
                var section = app.Selection.Sections[1];
                var target = WordReviewCom.HeaderFooter(doc, section.Index, story);
                string before = target == null ? "" :
                    WordReviewCom.TrimStoryText(target.Range.Text ?? "");
                string after = CapabilityArgs.S(a, "text", "");
                // Even-page apply writes CleanField-trimmed text; the
                // preview (and snapshot) must show that exact text.
                if (id.EndsWith("even_page", StringComparison.Ordinal))
                    after = after.Trim();
                string blocker = target == null ? "the section could not be resolved" :
                    WordReviewCom.HeaderFooterSnapshotBlocker(doc, target.Range, before, after);
                var notes = new List<string>();
                try
                {
                    if (target != null && target.LinkToPrevious)
                        notes.Add("This " + story + " is linked to the previous section; editing it affects every linked section.");
                }
                catch { }
                if (id.EndsWith("first_page", StringComparison.Ordinal))
                    notes.Add("Applying also enables Different First Page for this section (that setting is not journal-reverted).");
                if (id.EndsWith("even_page", StringComparison.Ordinal))
                    notes.Add("Applying also enables Different Odd/Even Headers for this section (that setting is not journal-reverted).");
                notes.Add(blocker == null
                    ? "Journal Reject can restore the current text."
                    : "Journal Reject cannot restore this " + story + " because " + blocker + ".");
                return new WritePreview
                {
                    ToolName = ToolNames.ExecuteOfficeCapability,
                    Title = "Word — " + id + " (section " + section.Index + ")",
                    Before = "Current " + story + " in " + doc.Name + ": \"" +
                        WordReview.OneLine(before, 600) + "\"",
                    After = "New " + story + ": \"" + WordReview.OneLine(after, 600) +
                        "\"\n" + string.Join("\n", notes.ToArray()),
                    ArgumentsJson = json
                };
            }
            if (id == "text.find_replace")
            {
                string find = CapabilityArgs.S(a, "find", "");
                string replace = CapabilityArgs.S(a, "replace", "");
                if (find.Length == 0)
                    throw new ArgumentException("find must not be empty.");
                if (find.Length > WordReview.MaxFindChars)
                    throw new ArgumentException(
                        "find exceeds Word's " + WordReview.MaxFindChars + "-character limit.");
                bool matchCase = CapabilityArgs.B(a, "matchCase", false);
                bool wholeWord = CapabilityArgs.B(a, "wholeWord", false);
                string before, after;
                int length = Math.Max(0, doc.Content.End - doc.Content.Start);
                if (length > WordReview.MaxSimulatedChars)
                {
                    before = "Document: " + doc.Name + " (" + length +
                        " chars, too large to count matches deterministically)";
                    after = "Replace every \"" + WordReview.OneLine(find, 200) +
                        "\" with \"" + WordReview.OneLine(replace, 200) +
                        "\" in the main story. Match count unknown; journal Reject is not available for this size.";
                }
                else
                {
                    var plan = WordReview.SimulateFindReplace(
                        doc.Content.Text ?? "", find, replace, matchCase, wholeWord);
                    string blocker = plan.NotReversibleReason;
                    if (blocker == null && (doc.TrackRevisions || doc.Revisions.Count > 0))
                        blocker = "tracked changes are present";
                    if (blocker == null && doc.Fields.Count > 0)
                        blocker = "the document contains fields";
                    // ^ codes / structural marks in find are interpreted
                    // by Word, so the literal simulation count would be
                    // wrong; say unknown instead of an exact-looking 0.
                    string countText = plan.MatchCountReliable
                        ? plan.MatchCount.ToString() : "an unknown number of";
                    before = "Document: " + doc.Name + "; " + countText +
                        " match(es) of \"" + WordReview.OneLine(find, 200) + "\"" +
                        (matchCase ? " (match case)" : "") +
                        (wholeWord ? " (whole word)" : "") + " in the main story." +
                        (plan.MatchCountReliable ? "" :
                            " (Word ^ codes/structural marks: match count cannot be simulated exactly.)") +
                        (doc.TrackRevisions ? " Track Changes is ON: replacements become tracked revisions." : "");
                    after = "Replace all " + countText + " with \"" +
                        WordReview.OneLine(replace, 200) + "\"." +
                        (plan.MatchCountReliable && plan.MatchCount == 0
                            ? " Nothing would change." : "") +
                        (blocker == null
                            ? " Journal Reject can undo this find/replace exactly."
                            : " Journal Reject cannot undo this because " + blocker + ".");
                }
                return new WritePreview
                {
                    ToolName = ToolNames.ExecuteOfficeCapability,
                    Title = "Word — text.find_replace",
                    Before = before, After = after, ArgumentsJson = json
                };
            }
            if (id == "review.accept_all" || id == "review.reject_all" ||
                id == "review.accept_selection" || id == "review.reject_selection")
            {
                bool accept = id.IndexOf("accept", StringComparison.Ordinal) >= 0;
                bool selectionOnly = id.EndsWith("selection", StringComparison.Ordinal);
                var revisions = selectionOnly ? app.Selection.Range.Revisions : doc.Revisions;
                int total = revisions.Count;
                string list = WordReview.FormatReviewList(
                    WordReviewCom.ReadRevisions(revisions, 20), total, doc.TrackRevisions);
                return new WritePreview
                {
                    ToolName = ToolNames.ExecuteOfficeCapability,
                    Title = "Word — " + id,
                    Before = (selectionOnly ? "Selection in " : "Document ") + doc.Name +
                        ":\n" + list,
                    After = (accept ? "Accept" : "Reject") + " all " + total +
                        " revision(s)" + (selectionOnly ? " in the selection" : "") +
                        ". This consumes the tracked changes (author/date/format history is lost) and cannot be journal-reverted; only Word's own Undo can step back immediately after.",
                    ArgumentsJson = json
                };
            }
            if (id == "review.accept_one" || id == "review.reject_one")
            {
                bool accept = id == "review.accept_one";
                int index = CapabilityArgs.I(a, "index", 0, 1, 100000);
                string key = CapabilityArgs.S(a, "key", "");
                int total = doc.Revisions.Count;
                var info = WordReviewCom.ReadRevisionAt(doc.Revisions, index);
                if (info == null)
                    throw new ArgumentException(
                        "index " + index + " is out of range: the document has " +
                        total + " revision(s). Re-read the review list " +
                        "(read_document_map) and use a current index.");
                if (!WordReview.MatchesKey(info, key))
                    throw new ArgumentException(
                        "Revision #" + index + " changed since the review " +
                        "list was read (key mismatch); nothing was decided. " +
                        "Re-read the review list and try again.");
                return new WritePreview
                {
                    ToolName = ToolNames.ExecuteOfficeCapability,
                    Title = "Word — " + id + " (#" + index + " of " + total + ")",
                    Before = "Document " + doc.Name + ":\n" +
                        WordReview.FormatReviewList(
                            new List<WordRevisionInfo> { info }, total,
                            doc.TrackRevisions),
                    After = (accept ? "Accept" : "Reject") + " only revision #" +
                        index + " (" + info.Type + "). This consumes that " +
                        "tracked change (author/date/format history is lost), " +
                        "cannot be journal-reverted, and renumbers the " +
                        "remaining revisions; only Word's own Undo can step " +
                        "back immediately after.",
                    ArgumentsJson = json
                };
            }
            if (id == "review.track_changes")
            {
                bool enabled = CapabilityArgs.B(a, "enabled", true);
                return new WritePreview
                {
                    ToolName = ToolNames.ExecuteOfficeCapability,
                    Title = "Word — review.track_changes",
                    Before = "Document: " + doc.Name + "; Track Changes is " +
                        (doc.TrackRevisions ? "ON" : "OFF") + "; " +
                        doc.Revisions.Count + " existing revision(s).",
                    After = "Turn Track Changes " + (enabled ? "ON" : "OFF") +
                        ". Existing revisions are kept either way.",
                    ArgumentsJson = json
                };
            }
            return null;
        }
        public static void Apply(Word.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root); var a=CapabilityArgs.Args(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.Word,id)) throw new ArgumentException("Unsupported Word capability: "+id);
            var doc=CapabilityArgs.ActiveWordDocument(app); if(doc==null) throw new InvalidOperationException("No active Word document."); var sel=app.Selection;
            Func<Word.Table> table=()=> { if(sel.Tables.Count<1) throw new InvalidOperationException("Selection is not inside a table."); return sel.Tables[1]; };
            switch(id)
            {
                case "paragraph.write": WordParagraphWriter.Apply(app,a); break;
                case "text.insert_before": sel.Range.InsertBefore(CapabilityArgs.S(a,"text","")); break;
                case "text.insert_after": sel.Range.InsertAfter(CapabilityArgs.S(a,"text","")); break;
                case "text.find_replace": { string findText=CapabilityArgs.S(a,"find",""); if(findText.Length==0) throw new ArgumentException("find must not be empty."); OMNIX.Core.Security.OfficeWriteSafety.ValidateWordFindReplace(findText,CapabilityArgs.S(a,"replace","")); if(findText.Length>WordReview.MaxFindChars) throw new ArgumentException("find exceeds Word's "+WordReview.MaxFindChars+"-character limit."); var f=doc.Content.Find; f.ClearFormatting(); f.Replacement.ClearFormatting(); f.Text=findText; f.Replacement.Text=CapabilityArgs.S(a,"replace",""); f.MatchCase=CapabilityArgs.B(a,"matchCase",false); f.MatchWholeWord=CapabilityArgs.B(a,"wholeWord",false); f.MatchWildcards=false; f.MatchSoundsLike=false; f.MatchAllWordForms=false; f.Forward=true; f.Wrap=Word.WdFindWrap.wdFindStop; f.Execute(Replace:Word.WdReplace.wdReplaceAll); break; }
                case "selection.font": { var ft=sel.Font; string n=CapabilityArgs.S(a,"name",""); if(n.Length>0)ft.Name=n; if(CapabilityArgs.Has(a, "size"))ft.Size=(float)CapabilityArgs.D(a,"size",11,6,96); if(CapabilityArgs.Has(a, "bold"))ft.Bold=CapabilityArgs.B(a,"bold")?-1:0; if(CapabilityArgs.Has(a, "italic"))ft.Italic=CapabilityArgs.B(a,"italic")?-1:0; if(CapabilityArgs.Has(a, "underline"))ft.Underline=CapabilityArgs.B(a,"underline")?Word.WdUnderline.wdUnderlineSingle:Word.WdUnderline.wdUnderlineNone; string color=CapabilityArgs.S(a,"color",""); if(color.Length>0)ft.Color=(Word.WdColor)CapabilityArgs.ColorOle(color); break; }
                case "selection.paragraph": { var p=sel.ParagraphFormat; string al=CapabilityArgs.S(a,"alignment",""); if(al=="left")p.Alignment=Word.WdParagraphAlignment.wdAlignParagraphLeft; else if(al=="center")p.Alignment=Word.WdParagraphAlignment.wdAlignParagraphCenter; else if(al=="right")p.Alignment=Word.WdParagraphAlignment.wdAlignParagraphRight; else if(al=="justify")p.Alignment=Word.WdParagraphAlignment.wdAlignParagraphJustify; if(CapabilityArgs.Has(a, "spaceBefore"))p.SpaceBefore=(float)CapabilityArgs.D(a,"spaceBefore",0,0,500); if(CapabilityArgs.Has(a, "spaceAfter"))p.SpaceAfter=(float)CapabilityArgs.D(a,"spaceAfter",0,0,500); if(CapabilityArgs.Has(a, "lineSpacing"))p.LineSpacing=(float)CapabilityArgs.D(a,"lineSpacing",12,1,500); break; }
                case "selection.style": sel.set_Style(CapabilityArgs.S(a,"style","Normal")); break;
                case "selection.bullets": if(CapabilityArgs.B(a,"enabled",true))sel.Range.ListFormat.ApplyBulletDefault();else sel.Range.ListFormat.RemoveNumbers(); break;
                case "selection.numbering": if(CapabilityArgs.B(a,"enabled",true))sel.Range.ListFormat.ApplyNumberDefault();else sel.Range.ListFormat.RemoveNumbers(); break;
                case "table.insert": { var t=doc.Tables.Add(sel.Range,CapabilityArgs.I(a,"rows",2,1,200),CapabilityArgs.I(a,"columns",2,1,63)); ApplyWordTableDesign(t); break; }
                case "table.add_row": { var t=table(); string pos=CapabilityArgs.S(a,"position","after").Trim().ToLowerInvariant(); if(pos!="after"&&pos!="before") throw new ArgumentException("position must be after or before."); Word.Row cur=null; try{cur=sel.Rows.Count>0?sel.Rows[1]:null;}catch{} if(cur==null) cur=t.Rows[1]; if(pos=="before")t.Rows.Add(cur);else if(cur.Index<t.Rows.Count)t.Rows.Add(t.Rows[cur.Index+1]);else t.Rows.Add(); break; }
                case "table.add_column": { var t=table(); string pos=CapabilityArgs.S(a,"position","after").Trim().ToLowerInvariant(); if(pos!="after"&&pos!="before") throw new ArgumentException("position must be after or before."); Word.Column cur=null; try{cur=sel.Columns.Count>0?sel.Columns[1]:null;}catch{} if(cur==null) cur=t.Columns[1]; if(pos=="before")t.Columns.Add(cur);else if(cur.Index<t.Columns.Count)t.Columns.Add(t.Columns[cur.Index+1]);else t.Columns.Add(); break; }
                case "table.autofit": { string m=CapabilityArgs.S(a,"mode","content"); table().AutoFitBehavior(m=="window"?Word.WdAutoFitBehavior.wdAutoFitWindow:m=="fixed"?Word.WdAutoFitBehavior.wdAutoFitFixed:Word.WdAutoFitBehavior.wdAutoFitContent); break; }
                case "break.page": sel.InsertBreak(Word.WdBreakType.wdPageBreak); break;
                case "break.section": { string t=CapabilityArgs.S(a,"type","nextPage"); sel.InsertBreak(t=="continuous"?Word.WdBreakType.wdSectionBreakContinuous:t=="evenPage"?Word.WdBreakType.wdSectionBreakEvenPage:t=="oddPage"?Word.WdBreakType.wdSectionBreakOddPage:Word.WdBreakType.wdSectionBreakNextPage); break; }
                case "header.set": sel.Sections[1].Headers[Word.WdHeaderFooterIndex.wdHeaderFooterPrimary].Range.Text=CapabilityArgs.S(a,"text",""); break;
                case "footer.set": sel.Sections[1].Footers[Word.WdHeaderFooterIndex.wdHeaderFooterPrimary].Range.Text=CapabilityArgs.S(a,"text",""); break;
                case "bookmark.add": { string n=CapabilityArgs.S(a,"name",""); if(doc.Bookmarks.Exists(n))doc.Bookmarks[n].Delete(); doc.Bookmarks.Add(n,sel.Range); break; }
                case "bookmark.delete": doc.Bookmarks[CapabilityArgs.S(a,"name","")].Delete(); break;
                case "comment.add": doc.Comments.Add(sel.Range,CapabilityArgs.S(a,"text","")); break;
                case "hyperlink.add": doc.Hyperlinks.Add(sel.Range,OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(CapabilityArgs.S(a,"url","")),Type.Missing,Type.Missing,CapabilityArgs.S(a,"text",sel.Text)); break;
                case "review.track_changes": doc.TrackRevisions=CapabilityArgs.B(a,"enabled",true); break;
                case "review.accept_all": doc.AcceptAllRevisions(); break;
                case "review.reject_all": doc.RejectAllRevisions(); break;
                case "review.accept_one": WordReviewCom.DecideRevision(doc,CapabilityArgs.I(a,"index",0,1,100000),CapabilityArgs.S(a,"key",""),true); break;
                case "review.reject_one": WordReviewCom.DecideRevision(doc,CapabilityArgs.I(a,"index",0,1,100000),CapabilityArgs.S(a,"key",""),false); break;
                case "page.orientation": { var setup=sel.Sections[1].PageSetup; var expected=CapabilityArgs.S(a,"orientation","portrait")=="landscape"?Word.WdOrientation.wdOrientLandscape:Word.WdOrientation.wdOrientPortrait; PageSetupGuard.Execute("execute_office_capability","page_setup","section1","unknown",id,true,new[]{new PageSetupSpec("Orientation",PageSetupValue.Enum,expected,()=>setup.Orientation,v=>setup.Orientation=(Word.WdOrientation)v)}); break; }
                case "page.margins": { var p=sel.Sections[1].PageSetup; PageSetupGuard.Execute("execute_office_capability","page_setup","section1","unknown",id,true,new[]{new PageSetupSpec("TopMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"top",72,0,1000),()=>p.TopMargin,v=>p.TopMargin=Convert.ToSingle(v)),new PageSetupSpec("BottomMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"bottom",72,0,1000),()=>p.BottomMargin,v=>p.BottomMargin=Convert.ToSingle(v)),new PageSetupSpec("LeftMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"left",72,0,1000),()=>p.LeftMargin,v=>p.LeftMargin=Convert.ToSingle(v)),new PageSetupSpec("RightMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"right",72,0,1000),()=>p.RightMargin,v=>p.RightMargin=Convert.ToSingle(v))}); break; }
                case "page.columns": { var p=sel.Sections[1].PageSetup; int count=CapabilityArgs.I(a,"count",1,1,12); PageSetupGuard.Execute("execute_office_capability","page_setup","section1","unknown",id,true,new[]{new PageSetupSpec("TextColumns.Count",PageSetupValue.Int,count,()=>p.TextColumns.Count,v=>p.TextColumns.SetCount(Convert.ToInt32(v)))}); break; }
                case "field.insert": doc.Fields.Add(sel.Range,Word.WdFieldType.wdFieldEmpty,OMNIX.Core.Security.OfficeWriteSafety.ValidateWordFieldCode(CapabilityArgs.S(a,"code","")),true); break;
                case "footnote.add": doc.Footnotes.Add(sel.Range,Type.Missing,CapabilityArgs.S(a,"text","")); break;
                case "endnote.add": doc.Endnotes.Add(sel.Range,Type.Missing,CapabilityArgs.S(a,"text","")); break;
                default: if (OfficeCapabilityExtensions.TryApplyWord(app,id,a)) break; throw new ArgumentException("Unsupported Word capability: "+id);
            }
        }
        // Deterministic design system for new Word tables: accent header
        // fill + white bold text, banded rows, header row repeated on
        // every page (DesignSystem.Word). Bounded to the inserted table.
        private static void ApplyWordTableDesign(Word.Table table)
        {
            try
            {
                int headerFill=Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.Word.TableHeaderFill);
                int headerFont=Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.Word.TableHeaderFont);
                int bandFill=Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.Word.TableBandFill);
                int ink=Agent.Database.DesignSystem.OleColor(
                    Agent.Database.DesignSystem.Ink);
                if(table.Rows.Count>=1)
                {
                    var header=table.Rows[1];
                    header.HeadingFormat=Agent.Database.DesignSystem.Word.TableHeaderRepeat?-1:0;
                    header.Range.Shading.BackgroundPatternColor=(Word.WdColor)headerFill;
                    header.Range.Font.Color=(Word.WdColor)headerFont;
                    header.Range.Font.Bold=Agent.Database.DesignSystem.Word.TableHeaderBold?-1:0;
                    header.Range.Font.Size=Agent.Database.DesignSystem.Word.BodyFontSize;
                    header.Range.ParagraphFormat.Alignment=Word.WdParagraphAlignment.wdAlignParagraphCenter;
                }
                for(int r=2;r<=Math.Min(table.Rows.Count,200);r++)
                {
                    var row=table.Rows[r];
                    row.Range.Font.Color=(Word.WdColor)ink;
                    row.Range.Font.Size=Agent.Database.DesignSystem.Word.BodyFontSize;
                    if(r%2==0)
                        row.Range.Shading.BackgroundPatternColor=(Word.WdColor)bandFill;
                }
            }
            catch { /* design is cosmetic; the table itself already exists */ }
        }
    }

    public static class PowerPointCapabilityEngine
    {
        public static WritePreview Prepare(Ppt.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.PowerPoint,id)) throw new ArgumentException("Unsupported PowerPoint capability: "+id);
            var p=CapabilityArgs.ActivePresentation(app); if(p==null) throw new InvalidOperationException("No active presentation.");
            string detail=CapabilityArgs.SafetyPreviewDetail(id,CapabilityArgs.Args(root)) ?? OfficeCapabilityMedia.DescribePreview(HostType.PowerPoint,id,CapabilityArgs.Args(root)) ?? OfficeCapabilityPowerPoint.DescribePreview(id,CapabilityArgs.Args(root));
            string pptAfter = detail ?? CapabilityArgs.PreviewDetail(id, CapabilityArgs.Args(root));
            return new WritePreview{ToolName=ToolNames.ExecuteOfficeCapability,Title="PowerPoint capability — "+id,
                TitleFa=CapabilityPreviewText.TitleFa("PowerPoint", id),
                SummaryEn="Run PowerPoint capability " + id, SummaryFa=CapabilityPreviewText.SummaryFa("PowerPoint", id),
                DetailsEn=CapabilityPreviewText.DetailsEn("Presentation: "+p.Name+"; slides="+p.Slides.Count, pptAfter),
                DetailsFa=CapabilityPreviewText.DetailsFa("ارائه: "+p.Name+"؛ اسلایدها="+Localization.BidiText.LocalizeDigits(p.Slides.Count.ToString(), true), pptAfter),
                Before="Presentation: "+p.Name+"; slides="+p.Slides.Count,After=pptAfter,ArgumentsJson=json};
        }
        public static void Apply(Ppt.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root); var a=CapabilityArgs.Args(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.PowerPoint,id)) throw new ArgumentException("Unsupported PowerPoint capability: "+id);
            var p=CapabilityArgs.ActivePresentation(app); if(p==null) throw new InvalidOperationException("No active presentation.");
            Func<Ppt.Slide> slide=()=>p.Slides[CapabilityArgs.I(a,"slide",1,1,p.Slides.Count)];
            Func<Ppt.Shape> shape=()=> { var s=slide(); string raw=CapabilityArgs.S(a,"shape","").Trim(); int ix; if(HostGuards.TryParseIntArg(raw,out ix)){ if(ix<1||ix>s.Shapes.Count) throw new ArgumentException("shape index must be between 1 and "+s.Shapes.Count+"."); return s.Shapes[ix]; } if(raw.Length==0) throw new ArgumentException("Missing shape."); return s.Shapes[raw]; };
            switch(id)
            {
                case "slide.add": { int ix=CapabilityArgs.I(a,"index",p.Slides.Count+1,1,p.Slides.Count+1); string l=CapabilityArgs.S(a,"layout","blank").Trim().ToLowerInvariant(); if(l!="blank"&&l!="title"&&l!="text") throw new ArgumentException("layout must be blank, title or text."); var layout=l=="title"?Ppt.PpSlideLayout.ppLayoutTitle:l=="text"?Ppt.PpSlideLayout.ppLayoutText:Ppt.PpSlideLayout.ppLayoutBlank; PowerPointMasterCom.AddSlide(p,ix,l!="blank",l=="text",layout); try{ if(app.ActiveWindow!=null) app.ActiveWindow.View.GotoSlide(ix); }catch{} break; }
                case "slide.delete": slide().Delete(); break;
                case "slide.duplicate": slide().Duplicate(); break;
                case "slide.move": slide().MoveTo(CapabilityArgs.I(a,"index",1,1,p.Slides.Count)); break;
                case "slide.background": { var s=slide(); s.FollowMasterBackground=Office.MsoTriState.msoFalse; s.Background.Fill.ForeColor.RGB=CapabilityArgs.ColorOle(CapabilityArgs.S(a,"color","")); s.Background.Fill.Solid(); break; }
                case "shape.textbox": { var sh=slide().Shapes.AddTextbox(Office.MsoTextOrientation.msoTextOrientationHorizontal,(float)CapabilityArgs.D(a,"left",50,0,5000),(float)CapabilityArgs.D(a,"top",50,0,5000),(float)CapabilityArgs.D(a,"width",300,1,5000),(float)CapabilityArgs.D(a,"height",100,1,5000)); string text=CapabilityArgs.S(a,"text",""); sh.TextFrame.TextRange.Text=text; PowerPointMasterCom.ApplyTextDesign(slide(),sh,text,false); try{sh.Select();}catch{} break; }
                case "shape.add": { string t=PowerPointFidelity.ValidateAutoShapeType(CapabilityArgs.S(a,"type","rectangle")); float left=(float)CapabilityArgs.D(a,"left",50,0,5000),top=(float)CapabilityArgs.D(a,"top",50,0,5000),width=(float)CapabilityArgs.D(a,"width",200,1,5000),height=(float)CapabilityArgs.D(a,"height",100,1,5000); Ppt.Shape sh; if(t=="line") sh=slide().Shapes.AddLine(left,top,left+width,top+height); else sh=slide().Shapes.AddShape(OfficeCapabilityPowerPoint.MapAutoShape(t),left,top,width,height); try{sh.Select();}catch{} break; }
                case "shape.delete": shape().Delete(); break;
                case "shape.text": { var sh=shape(); if(sh.HasTextFrame!=Office.MsoTriState.msoTrue) throw new InvalidOperationException("Shape has no text frame."); string text=CapabilityArgs.S(a,"text",""); sh.TextFrame.TextRange.Text=text; if(!string.Equals(Agent.OfficePostconditions.NormalizeLineEndings(sh.TextFrame.TextRange.Text),Agent.OfficePostconditions.NormalizeLineEndings(text),StringComparison.Ordinal)) throw new InvalidOperationException("Shape text read-back verification failed; inspect the shape before retrying."); break; }
                case "shape.position": { var sh=shape(); if(CapabilityArgs.Has(a, "left"))sh.Left=(float)CapabilityArgs.D(a,"left",sh.Left,-5000,10000);if(CapabilityArgs.Has(a, "top"))sh.Top=(float)CapabilityArgs.D(a,"top",sh.Top,-5000,10000);if(CapabilityArgs.Has(a, "width"))sh.Width=(float)CapabilityArgs.D(a,"width",sh.Width,1,10000);if(CapabilityArgs.Has(a, "height"))sh.Height=(float)CapabilityArgs.D(a,"height",sh.Height,1,10000);break; }
                case "shape.format": { var sh=shape(); string fc=CapabilityArgs.S(a,"fillColor","");if(fc.Length>0){sh.Fill.ForeColor.RGB=CapabilityArgs.ColorOle(fc);sh.Fill.Solid();}string lc=CapabilityArgs.S(a,"lineColor","");if(lc.Length>0)sh.Line.ForeColor.RGB=CapabilityArgs.ColorOle(lc);if(sh.HasTextFrame==Office.MsoTriState.msoTrue){var ft=sh.TextFrame.TextRange.Font;string tc=CapabilityArgs.S(a,"fontColor","");if(tc.Length>0)ft.Color.RGB=CapabilityArgs.ColorOle(tc);if(CapabilityArgs.Has(a, "fontSize"))ft.Size=(float)Agent.Database.DesignSystem.Ppt.ClampFontSize(CapabilityArgs.D(a,"fontSize",18,6,96));if(CapabilityArgs.Has(a, "bold"))ft.Bold=CapabilityArgs.B(a,"bold")?Office.MsoTriState.msoTrue:Office.MsoTriState.msoFalse;}break; }
                case "shape.zorder": { var sh=shape(); string pos=CapabilityArgs.S(a,"position","front").Trim().ToLowerInvariant(); if(pos!="front"&&pos!="back"&&pos!="forward"&&pos!="backward") throw new ArgumentException("position must be front, back, forward or backward."); sh.ZOrder(pos=="back"?Office.MsoZOrderCmd.msoSendToBack:pos=="forward"?Office.MsoZOrderCmd.msoBringForward:pos=="backward"?Office.MsoZOrderCmd.msoSendBackward:Office.MsoZOrderCmd.msoBringToFront);break; }
                case "shape.align": { var sh=shape(); string al=CapabilityArgs.S(a,"alignment","left").Trim().ToLowerInvariant(); if(al!="left"&&al!="center"&&al!="right"&&al!="top"&&al!="middle"&&al!="bottom") throw new ArgumentException("alignment must be left, center, right, top, middle or bottom."); try{ if(app.ActiveWindow!=null) app.ActiveWindow.View.GotoSlide(slide().SlideIndex); }catch{} sh.Select(); var range=app.ActiveWindow.Selection.ShapeRange; range.Align(al=="center"?Office.MsoAlignCmd.msoAlignCenters:al=="right"?Office.MsoAlignCmd.msoAlignRights:al=="top"?Office.MsoAlignCmd.msoAlignTops:al=="middle"?Office.MsoAlignCmd.msoAlignMiddles:al=="bottom"?Office.MsoAlignCmd.msoAlignBottoms:Office.MsoAlignCmd.msoAlignLefts,Office.MsoTriState.msoTrue);break; }
                case "table.add": { var sh=slide().Shapes.AddTable(CapabilityArgs.I(a,"rows",2,1,75),CapabilityArgs.I(a,"columns",2,1,75),(float)CapabilityArgs.D(a,"left",50,0,5000),(float)CapabilityArgs.D(a,"top",50,0,5000),(float)CapabilityArgs.D(a,"width",500,1,5000),(float)CapabilityArgs.D(a,"height",200,1,5000)); PowerPointMasterCom.ApplyTableDesign(slide(),sh); try{sh.Select();}catch{} break; }
                case "table.cell_text": { var sh=shape(); if(sh.HasTable!=Office.MsoTriState.msoTrue)throw new InvalidOperationException("Shape is not a table."); var cellRange=sh.Table.Cell(CapabilityArgs.I(a,"row",1,1,sh.Table.Rows.Count),CapabilityArgs.I(a,"column",1,1,sh.Table.Columns.Count)).Shape.TextFrame.TextRange; string text=CapabilityArgs.S(a,"text",""); cellRange.Text=text; if(!string.Equals(Agent.OfficePostconditions.NormalizeLineEndings(cellRange.Text),Agent.OfficePostconditions.NormalizeLineEndings(text),StringComparison.Ordinal)) throw new InvalidOperationException("Table cell text read-back verification failed; inspect the cell before retrying."); break; }
                case "notes.set": { var sh=CapabilityArgs.NotesBodyShape(slide()); if(sh==null||sh.TextFrame==null) throw new InvalidOperationException("Speaker-notes placeholder is unavailable on this slide."); string text=CapabilityArgs.S(a,"text",""); sh.TextFrame.TextRange.Text=text; if(!PowerPointFidelity.SameText(sh.TextFrame.TextRange.Text,text)) throw new InvalidOperationException("Speaker-notes read-back verification failed; inspect the notes before retrying."); break; }
                case "hyperlink.add": { var sh=shape(); sh.ActionSettings[Ppt.PpMouseActivation.ppMouseClick].Action=Ppt.PpActionType.ppActionHyperlink; sh.ActionSettings[Ppt.PpMouseActivation.ppMouseClick].Hyperlink.Address=OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(CapabilityArgs.S(a,"url",""));break; }
                case "animation.fade": slide().TimeLine.MainSequence.AddEffect(shape(),Ppt.MsoAnimEffect.msoAnimEffectFade,Ppt.MsoAnimateByLevel.msoAnimateLevelNone,Ppt.MsoAnimTriggerType.msoAnimTriggerAfterPrevious); break;
                case "transition.fade": slide().SlideShowTransition.EntryEffect=Ppt.PpEntryEffect.ppEffectFadeSmoothly; break;
                default: if (OfficeCapabilityExtensions.TryApplyPowerPoint(app,id,a)) break; throw new ArgumentException("Unsupported PowerPoint capability: "+id);
            }
        }

    }
}
