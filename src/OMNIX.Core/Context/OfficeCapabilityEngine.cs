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

        private static readonly Dictionary<HostType, int> Counts =
            new Dictionary<HostType, int>();

        public static int CountForHost(HostType host)
        {
            lock (Counts)
            {
                int count;
                if (!Counts.TryGetValue(host, out count))
                {
                    // Round 17: this computed the miss as
                    // CountForHost(host) -- identical-argument
                    // self-recursion, StackOverflowException in
                    // the workspace-startup Prelude via
                    // OfficeReference.Search. Count Items directly.
                    count = Items.Count(x => x.Host == host);
                    Counts[host] = count;
                }
                return count;
            }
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
                    CountForHost(host) +
                    "؛ نتیجه‌ها=" + matches.Count +
                    "؛ شروع صفحه=" + offset, true));
            else
                sb.AppendLine("Host=" + host + "; implementedCapabilities=" + CountForHost(host) +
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
            x.Add(C(HostType.Excel,"worksheet.add","Worksheet","Add a new worksheet without overwriting an existing one.","name(optional, default Sheet)"));
            x.Add(C(HostType.Excel,"worksheet.rename","Worksheet","Rename an existing worksheet.","sheet,newName"));
            x.Add(C(HostType.Excel,"worksheet.move","Worksheet","Move a worksheet to a one-based position.","sheet,index"));
            x.Add(C(HostType.Excel,"worksheet.visibility","Worksheet","Show, hide, or very-hide a worksheet.","sheet,state=visible|hidden|veryHidden"));
            x.Add(C(HostType.Excel,"worksheet.tab_color","Worksheet","Set worksheet tab color (items=[{sheet,color}] batches many sheets in one stage).","sheet,color=#RRGGBB OR items=[{sheet,color}]"));
            x.Add(C(HostType.Excel,"sheet.heading","Layout","Create a separate framed title in an EMPTY range above the data table. Refuses to overwrite content.","sheet,address,text"));
            x.Add(C(HostType.Excel,"range.clear_contents","Range","Clear values/formulas but keep formatting.","sheet,address"));
            x.Add(C(HostType.Excel,"range.clear_formats","Range","Clear formatting but keep values/formulas.","sheet,address"));
            x.Add(C(HostType.Excel,"range.insert_rows","Range","Insert entire rows at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.delete_rows","Range","Delete entire rows at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.insert_columns","Range","Insert entire columns at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.delete_columns","Range","Delete entire columns at the target.","sheet,address"));
            x.Add(C(HostType.Excel,"range.merge","Range","Merge a bounded contiguous range.","sheet,address"));
            x.Add(C(HostType.Excel,"range.unmerge","Range","Unmerge a bounded range.","sheet,address"));
            x.Add(C(HostType.Excel,"range.autofit","Layout","AutoFit rows and/or columns.","sheet,address,rows=true,columns=true (defaults: both)"));
            x.Add(C(HostType.Excel,"range.column_width","Layout","Set column width for target columns.","sheet,address,width"));
            x.Add(C(HostType.Excel,"range.row_height","Layout","Set row height for target rows.","sheet,address,height"));
            x.Add(C(HostType.Excel,"range.hide_rows","Layout","Hide or unhide target rows.","sheet,address,hidden=true|false"));
            x.Add(C(HostType.Excel,"range.hide_columns","Layout","Hide or unhide target columns.","sheet,address,hidden=true|false"));
            x.Add(C(HostType.Excel,"range.find_replace","Editing","Find/replace within a bounded range.","sheet,address,find,replace,matchCase=false"));
            x.Add(C(HostType.Excel,"range.remove_duplicates","Data","Remove duplicate rows using one-based column indices relative to the range.","sheet,address,columns=[1,2],hasHeader=true"));
            x.Add(C(HostType.Excel,"validation.list","Data Validation","Apply list validation to a range (ignoreBlank=false makes blank invalid).","sheet,address,source,ignoreBlank=true"));
            x.Add(C(HostType.Excel,"validation.batch","Data Validation","Apply many typed validations (list/decimal/date/text_length/custom_formula items) across sheets in one stage; each item names its sheet and is validated and read back exactly as a standalone validation.","sheet,address,items=[{capability,sheet,address,...}]"));
            x.Add(C(HostType.Excel,"validation.clear","Data Validation","Remove data validation from a range.","sheet,address"));
            x.Add(C(HostType.Excel,"filter.apply","Filter","Apply AutoFilter criteria to one field of a range/table.","sheet,address,field(default 1),criteria"));
            x.Add(C(HostType.Excel,"filter.clear","Filter","Clear active worksheet filters.","sheet"));
            x.Add(C(HostType.Excel,"sort.range","Sort","Sort a rectangular range by a key column.","sheet,address,keyColumn(default 1),descending=false,hasHeader=true"));
            x.Add(C(HostType.Excel,"window.freeze_panes","View","Freeze panes above/left of the target cell (items=[{sheet,address}] batches many sheets in one stage).","sheet,address OR items=[{sheet,address}]"));
            x.Add(C(HostType.Excel,"window.unfreeze_panes","View","Remove frozen panes.","sheet"));
            x.Add(C(HostType.Excel,"name.define","Names","Create/update a workbook-level named range.","name,sheet,address"));
            x.Add(C(HostType.Excel,"name.delete","Names","Delete a workbook-level defined name.","name"));
            x.Add(C(HostType.Excel,"hyperlink.add","Links","Add a hyperlink (https/http/mailto/#anchor only) to a cell/range.","sheet,address,url,text(optional, defaults to the cell text)"));
            x.Add(C(HostType.Excel,"note.add","Notes","Add or replace a legacy cell note/comment.","sheet,address,text"));
            x.Add(C(HostType.Excel,"note.delete","Notes","Delete a legacy cell note/comment.","sheet,address"));
            x.Add(C(HostType.Excel,"table.create","Table","Create an Excel ListObject from an existing range.","sheet,address,name(optional),style=TableStyleMedium2"));
            x.Add(C(HostType.Excel,"table.delete","Table","Unlist or delete a named table.","sheet,name,deleteData=false"));
            x.Add(C(HostType.Excel,"chart.create","Chart","Create a chart from a source range.","sheet,address,name(optional),type=column|bar|line|pie (default column),title(optional),categoryField+valueFields[](optional selected header columns)"));
            x.Add(C(HostType.Excel,"chart.delete","Chart","Delete a named embedded chart.","sheet,name"));
            x.Add(C(HostType.Excel,"chart.title","Chart","Set chart title text.","sheet,name,title"));
            x.Add(C(HostType.Excel,"page.orientation","Page Layout","Set portrait or landscape orientation.","sheet,orientation=portrait|landscape"));
            x.Add(C(HostType.Excel,"page.fit","Page Layout","Fit worksheet printout to pages wide/tall.","sheet,pagesWide,pagesTall"));
            x.Add(C(HostType.Excel,"print_area.set","Page Layout","Set worksheet print area (one area, several comma-separated areas, whole rows $1:$100 or whole columns $A:$J).","sheet,address"));
            x.Add(C(HostType.Excel,"print_area.clear","Page Layout","Clear worksheet print area.","sheet"));

            // Word — content, formatting, document structure, review and layout.
            x.Add(C(HostType.Word,"paragraph.write","Document Structure","Write one exact paragraph with inspected expectedBefore; append without gaps and apply a native title/heading/body style. Blank-document guard available.","paragraph,text,expectedBefore,role=title|heading|body,rtl=true|false (default true),requireBlankDocument=true|false (default false)"));
            x.Add(C(HostType.Word,"text.insert_before","Editing","Insert text before current selection.","text (required)"));
            x.Add(C(HostType.Word,"text.insert_after","Editing","Insert text after current selection.","text (required)"));
            x.Add(C(HostType.Word,"text.find_replace","Editing","Find/replace plain text within the main document story (wildcards off). Preview shows the exact match count; plain-text replacements are journal-reversible.","find,replace (required; pass \"\" to delete matches),matchCase=false,wholeWord=false"));
            x.Add(C(HostType.Word,"selection.font","Formatting","Format current selection font.","name,size,bold,italic,underline,color=#RRGGBB (at least one; omitted unchanged)"));
            x.Add(C(HostType.Word,"selection.paragraph","Formatting","Format current selection paragraphs.","alignment=left|center|right|justify,spaceBefore,spaceAfter,lineSpacing (at least one; omitted unchanged)"));
            x.Add(C(HostType.Word,"selection.style","Styles","Apply a named Word style to current selection.","style"));
            x.Add(C(HostType.Word,"selection.bullets","Lists","Apply/remove bullets on selected paragraphs.","enabled=true|false"));
            x.Add(C(HostType.Word,"selection.numbering","Lists","Apply/remove numbering on selected paragraphs.","enabled=true|false"));
            x.Add(C(HostType.Word,"table.insert","Tables","Insert a table at current selection (defaults rows=2,columns=2).","rows,columns"));
            x.Add(C(HostType.Word,"table.add_row","Tables","Add a row to a selected/containing table.","position=after|before (default after)"));
            x.Add(C(HostType.Word,"table.add_column","Tables","Add a column to a selected/containing table.","position=after|before (default after)"));
            x.Add(C(HostType.Word,"table.autofit","Tables","AutoFit selected/containing table.","mode=content|window|fixed"));
            x.Add(C(HostType.Word,"break.page","Document Structure","Insert a page break at current selection.",""));
            x.Add(C(HostType.Word,"break.section","Document Structure","Insert a section break.","type=nextPage|continuous|evenPage|oddPage (default nextPage)"));
            x.Add(C(HostType.Word,"header.set","Headers/Footers","Set primary header text for current section. Preview shows current header text; text-only headers are journal-reversible.","text"));
            x.Add(C(HostType.Word,"footer.set","Headers/Footers","Set primary footer text for current section. Preview shows current footer text; text-only footers are journal-reversible.","text"));
            x.Add(C(HostType.Word,"bookmark.add","Bookmarks","Create a bookmark at current selection, replacing (deleting) any same-name bookmark; replacing cannot be journal-reverted.","name"));
            x.Add(C(HostType.Word,"bookmark.delete","Bookmarks","Delete a bookmark by name. Journal-reversible while the document text is unchanged.","name"));
            x.Add(C(HostType.Word,"comment.add","Review","Add a comment to current selection.","text (required)"));
            x.Add(C(HostType.Word,"hyperlink.add","Links","Add hyperlink (https/http/mailto/#anchor only) to current selection (display text defaults to the selection).","url,text(optional)"));
            x.Add(C(HostType.Word,"review.track_changes","Review","Enable or disable Track Changes.","enabled=true|false"));
            x.Add(C(HostType.Word,"review.accept_all","Review","Accept all revisions in active document. Preview lists the tracked changes first (read_document_map lists them without changing anything); accepting cannot be journal-reverted.",""));
            x.Add(C(HostType.Word,"review.reject_all","Review","Reject all revisions in active document. Preview lists the tracked changes first (read_document_map lists them without changing anything); rejecting cannot be journal-reverted.",""));
            x.Add(C(HostType.Word,"review.accept_one","Review","Accept ONE tracked change by its 1-based index from the read_document_map review list. Pass key=<key from the list> so a shifted index cannot accept the wrong revision; preview shows that exact revision; accepting cannot be journal-reverted.","index,key"));
            x.Add(C(HostType.Word,"review.reject_one","Review","Reject ONE tracked change by its 1-based index from the read_document_map review list. Pass key=<key from the list> so a shifted index cannot reject the wrong revision; preview shows that exact revision; rejecting cannot be journal-reverted.","index,key"));
            x.Add(C(HostType.Word,"page.orientation","Page Layout","Set current section orientation.","orientation=portrait|landscape"));
            x.Add(C(HostType.Word,"page.margins","Page Layout","Set current section margins in points.","top,bottom,left,right (at least one; omitted unchanged)"));
            x.Add(C(HostType.Word,"page.columns","Page Layout","Set text column count in current section.","count"));
            x.Add(C(HostType.Word,"field.insert","Fields","Insert a document-local Word field (PAGE, NUMPAGES, DATE, SEQ name, REF bookmark; no external-file/macro fields) at current selection.","code"));
            x.Add(C(HostType.Word,"footnote.add","References","Add a footnote at current selection.","text (required)"));
            x.Add(C(HostType.Word,"endnote.add","References","Add an endnote at current selection.","text (required)"));

            // PowerPoint — slides, shapes, text, tables, alignment, notes, animation.
            x.Add(C(HostType.PowerPoint,"slide.add","Slides","Add a slide at a one-based position.","index,layout=blank|title|text (defaults: appended at end, blank)"));
            x.Add(C(HostType.PowerPoint,"slide.delete","Slides","Delete a slide (explicit slide index required; cannot be journal-reverted).","slide"));
            x.Add(C(HostType.PowerPoint,"slide.duplicate","Slides","Duplicate a slide.","slide"));
            x.Add(C(HostType.PowerPoint,"slide.move","Slides","Move a slide to a one-based position.","slide,index"));
            x.Add(C(HostType.PowerPoint,"slide.background","Design","Set solid slide background color.","slide,color=#RRGGBB"));
            x.Add(C(HostType.PowerPoint,"shape.textbox","Shapes","Add a text box (text required; geometry defaults left=50,top=50,width=300,height=100).","slide,left,top,width,height,text"));
            x.Add(C(HostType.PowerPoint,"shape.add","Shapes","Add a whitelisted AutoShape (rectangle, ellipse, line, roundedRectangle, arrow, triangle, diamond, pentagon, hexagon, octagon, heart, cloud, sun, moon, chevron, cube, cylinder, donut, parallelogram, trapezoid, cross, leftArrow, upArrow, downArrow).","slide,type,left=50,top=50,width=200,height=100"));
            x.Add(C(HostType.PowerPoint,"shape.delete","Shapes","Delete a shape by one-based index or unambiguous name (cannot be journal-reverted).","slide,shape"));
            x.Add(C(HostType.PowerPoint,"shape.text","Text","Set shape text.","slide,shape,text"));
            x.Add(C(HostType.PowerPoint,"shape.position","Shapes","Set shape position and size.","slide,shape,left,top,width,height (at least one; omitted unchanged)"));
            x.Add(C(HostType.PowerPoint,"shape.format","Shapes","Format fill/line/text for a shape.","slide,shape,fillColor,lineColor,fontColor,fontSize,bold (at least one; omitted unchanged)"));
            x.Add(C(HostType.PowerPoint,"shape.zorder","Shapes","Move shape front/back.","slide,shape,position=front|back|forward|backward"));
            x.Add(C(HostType.PowerPoint,"shape.align","Arrange","Align selected shape against slide.","slide,shape,alignment=left|center|right|top|middle|bottom"));
            x.Add(C(HostType.PowerPoint,"table.add","Tables","Add a table to a slide (defaults rows=2,columns=2,left=50,top=50,width=500,height=200).","slide,rows,columns,left,top,width,height"));
            x.Add(C(HostType.PowerPoint,"table.cell_text","Tables","Set table cell text.","slide,shape,row,column,text"));
            x.Add(C(HostType.PowerPoint,"notes.set","Notes","Set speaker notes body.","slide,text"));
            x.Add(C(HostType.PowerPoint,"hyperlink.add","Links","Add hyperlink (https/http/mailto/#anchor only) to a shape.","slide,shape,url"));
            x.Add(C(HostType.PowerPoint,"animation.fade","Animations","Add a fade entrance animation to a shape (after-previous trigger).","slide,shape"));
            x.Add(C(HostType.PowerPoint,"transition.fade","Transitions","Apply a smooth fade transition to a slide (duration unchanged).","slide"));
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

        // Argument keys case-insensitive like ToolArguments:
        // {"Capability":...} / {"Sheet":...} from weak models must
        // not read as missing. Exact-case key wins.
        private static JToken Token(JObject o, string key)
        {
            if (o == null) return null;
            var exact = o[key];
            if (exact != null) return exact;
            foreach (var prop in o.Properties())
                if (string.Equals(prop.Name, key,
                        StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
            return null;
        }
        public static string S(JObject o, string key, string fallback = "")
        {
            // Explicit JSON null means absent, exactly as the preview
            // validators treat it; argument keys are case-insensitive
            // via Token (exact case wins). Composite args stringified
            // to JSON text were written literally: a shape error must
            // be a repair error, never text. Scalars still coerce.
            var t=Token(o,key);
            if(t==null||t.Type==JTokenType.Null) return fallback;
            if(t.Type==JTokenType.Object||t.Type==JTokenType.Array)
                throw new ArgumentException(key+" must be a string.");
            return t.ToString();
        }
        // Presence means a real value: an explicit JSON null is absent,
        // exactly as preview validators treat it. A bare a[key]!=null
        // check let {"bold":null} unbold and {"fontSize":null} reset
        // the size to the fallback at apply, unseen in the preview.
        public static bool Has(JObject o,string key)
        {
            var t=Token(o,key);
            return t!=null && t.Type!=JTokenType.Null;
        }
        /// <summary>Text argument that must be present and a string:
        /// absent/null/non-string used to clear shape/cell/notes/
        /// header text exactly like an explicit "", so a forgotten
        /// argument erased content. Explicit "" stays the intentional
        /// clear and previews as one.</summary>
        public static string RequiredText(JObject o, string key = "text")
        {
            var t = o == null ? null : Token(o, key);
            if (t == null || t.Type != Newtonsoft.Json.Linq.JTokenType.String)
                throw new ArgumentException(key +
                    " is required and must be a string (use \"\" to clear the text).");
            return t.ToString();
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
            var t=Token(o,key); if(t==null||t.Type==JTokenType.Null) return fallback; bool v; if(bool.TryParse(t.ToString(),out v)) return v;
            string raw=HostGuards.NormalizeNumericText(t.ToString().Trim());
            if(raw=="1") return true; if(raw=="0") return false;
            throw new ArgumentException(key+" must be true or false.");
        }
        public static int ColorOle(string raw)
        {
            // Weak models pad hex colours (" #FF0000 "); the
            // journal expectation is the trimmed hex, so apply
            // must accept and land exactly that colour.
            raw=(raw??"").Trim();
            if(raw.Length!=7||raw[0]!='#'||!raw.Substring(1).All(Uri.IsHexDigit))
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
                json = PowerPointFidelity.TruncateSafe(json, 2000) + "…[+" + (json.Length - 2000) + " more chars]";
            return "Execute " + id + " with arguments: " + json;
        }

        // Secret-shaped keys are redacted at any depth and
        // casing: the preview text is journalled/exported,
        // unlike ArgumentsJson which stays local for Apply.
        // Shared with the pure test slice via LogRedactor.
        private static void RedactPreviewSecrets(JToken token)
        {
            LogRedactor.RedactPreviewSecrets(token);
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
            // Explicit null = omitted at the top level only: presence
            // gates (bare presence checks) must not apply the fallback as
            // a real value. Nested nulls stay meaningful. Clone so
            // stripping never mutates the caller's parsed root.
            var stripped = (JObject)obj.DeepClone();
            foreach (var prop in stripped.Properties()
                         .Where(p => p.Value.Type == JTokenType.Null).ToList())
                prop.Remove();
            return stripped;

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
                case "shape.text":
                case "table.cell_text":
                case "notes.set":
                case "header.set":
                case "footer.set":
                case "header.first_page":
                case "footer.first_page":
                case "header.even_page":
                case "footer.even_page":
                {
                    string text = id.StartsWith("header.") ||
                        id.StartsWith("footer.")
                        ? WordReview.AppliedHeaderFooterText(id,
                            RequiredText(a))
                        : RequiredText(a);
                    string what = id == "shape.text" ? "shape text"
                        : id == "table.cell_text" ? "table cell text"
                        : id == "notes.set" ? "speaker notes"
                        : id.Replace('.', ' ') + " text";
                    if (text.Length == 0)
                        return "Clear " + what + " (explicit empty text).";
                    string shown = text.Length > 600
                        ? PowerPointFidelity.TruncateSafe(text, 600) + "…[+" +
                          (text.Length - 600) + " more chars]"
                        : text;
                    return "Set " + what + " to: \"" + shown + "\"";
                }
                case "shape.alt_text":
                    // Absent altText/title/footer text meant clear,
                    // exactly like shape.text before RequiredText.
                    RequiredText(a, "altText");
                    return null;
                case "chart.title":
                    RequiredText(a, "title");
                    return null;
                case "slide.footer":
                    RequiredText(a, "text");
                    return null;
                case "shape.position":
                    PowerPointFidelity.ValidateShapePositionArgs(a);
                    return null;
                case "text.margins":
                    PowerPointFidelity.ValidateTextMarginsArgs(a);
                    return null;
                case "shape.rename":
                {
                    string name = S(a, "name", "").Trim();
                    if (name.Length == 0 || name.Length > 100)
                        throw new ArgumentException(
                            "name must be 1-100 characters.");
                    return null;
                }
                case "slide.delete":
                case "slide.duplicate":
                    if (!CapabilityArgs.Has(a, "slide"))
                        throw new ArgumentException(
                            id + " needs an explicit slide (no silent slide 1).");
                    return null;
                case "slide.move":
                    if (!CapabilityArgs.Has(a, "slide") ||
                        !CapabilityArgs.Has(a, "index"))
                        throw new ArgumentException(
                            "slide.move needs explicit slide and index (no silent slide 1).");
                    return null;
                case "hyperlink.add":
                    return "Add hyperlink to: " +
                        OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(CapabilityArgs.S(a, "url", ""));
                case "field.insert":
                    return "Insert Word field: " +
                        OMNIX.Core.Security.OfficeWriteSafety.ValidateWordFieldCode(CapabilityArgs.S(a, "code", ""));
                case "validation.list":
                    return "Apply drop-down list validation from: " +
                        OMNIX.Core.Security.OfficeWriteSafety.ValidateValidationListSource(CapabilityArgs.S(a, "source", ""));
                case "validation.batch":
                {
                    var items = a["items"] as JArray;
                    if (items == null || items.Count < 1 ||
                        items.Count > 32)
                        throw new ArgumentException(
                            "validation.batch items must contain 1-32 validations.");
                    var targets = new System.Collections.Generic.List<string>();
                    foreach (var token in items)
                    {
                        var item = token as JObject;
                        if (item == null)
                            throw new ArgumentException(
                                "validation.batch items must be objects.");
                        string cap = CapabilityArgs.S(item, "capability", "")
                            .Trim().ToLowerInvariant();
                        if (cap == "validation.list")
                            OMNIX.Core.Security.OfficeWriteSafety
                                .ValidateValidationListSource(
                                    CapabilityArgs.S(item, "source", ""));
                        else if (cap == "validation.custom_formula")
                            OMNIX.Core.Security.OfficeWriteSafety
                                .ValidateConditionalFormula(
                                    CapabilityArgs.S(item, "formula", ""));
                        else if (cap != "validation.decimal" &&
                                 cap != "validation.date" &&
                                 cap != "validation.text_length")
                            throw new ArgumentException(
                                "validation.batch item capability " + cap +
                                " is not a typed validation.");
                        // Name the sheet too (cycle12): items
                        // span sheets in one compiled stage,
                        // and a preview naming only ranges hid
                        // which sheets the confirmation covers.
                        string itemSheet =
                            CapabilityArgs.S(item, "sheet", "");
                        if (string.IsNullOrWhiteSpace(itemSheet))
                            itemSheet =
                                CapabilityArgs.S(a, "sheet", "");
                        targets.Add(cap + " " + itemSheet +
                            "!" +
                            CapabilityArgs.S(item, "address", ""));
                    }
                    return "Apply " + items.Count +
                        " data validations in one batch: " +
                        string.Join(", ", targets) + ".";
                }
                case "conditional.formula":
                {
                    var cfItems = a["items"] as JArray;
                    if (cfItems == null)
                        return "Apply conditional formatting with formula: " +
                            OMNIX.Core.Security.OfficeWriteSafety.ValidateConditionalFormula(CapabilityArgs.S(a, "formula", ""));
                    // Batched: validate every item formula before
                    // confirmation and name every target sheet;
                    // reading only the (absent) top-level formula
                    // refused a valid batch / hid its targets.
                    var cfTargets = new System.Collections.Generic.List<string>();
                    foreach (var token in cfItems)
                    {
                        var item = token as JObject;
                        if (item == null)
                            throw new ArgumentException(
                                "conditional.formula items must be objects.");
                        cfTargets.Add(
                            CapabilityArgs.S(item, "sheet", "") + "!" +
                            CapabilityArgs.S(item, "address", "") + " " +
                            OMNIX.Core.Security.OfficeWriteSafety.ValidateConditionalFormula(
                                CapabilityArgs.S(item, "formula", "")));
                    }
                    return "Apply conditional formatting on " +
                        cfItems.Count + " sheets: " +
                        string.Join(", ", cfTargets) + ".";
                }
                case "conditional.cell_value":
                {
                    // Batched negative-balance guards (cycle10):
                    // name every target sheet/range/operator
                    // before confirmation; the top-level
                    // sheet/address mirror only the first item.
                    // Item arguments themselves are validated by
                    // ValidateFeatureArgs in Prepare/Apply.
                    var cvItems = a["items"] as JArray;
                    if (cvItems == null) return null;
                    var cvTargets = new System.Collections.Generic.List<string>();
                    foreach (var token in cvItems)
                    {
                        var item = token as JObject;
                        if (item == null)
                            throw new ArgumentException(
                                "conditional.cell_value items must be objects.");
                        cvTargets.Add(
                            CapabilityArgs.S(item, "sheet", "") + "!" +
                            CapabilityArgs.S(item, "address", "") + " " +
                            CapabilityArgs.S(item, "operator", "") + " " +
                            CapabilityArgs.S(item, "minOrValue", ""));
                    }
                    return "Apply conditional formatting on " +
                        cvItems.Count + " sheets: " +
                        string.Join(", ", cvTargets) + ".";
                }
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
                // Irreversible deletes: the generic preview showed
                // only raw JSON, with no count/target and no word
                // that Journal Reject cannot undo them. Name the
                // target and the honest limit before approval.
                case "bookmark.add":
                    return "Create bookmark '" +
                        OMNIX.Core.Tools.WordLane.ValidateBookmarkName(
                            CapabilityArgs.S(a, "name", "")) +
                        "' at the current selection. If a bookmark with " +
                        "that name exists it is deleted and replaced; " +
                        "replacing cannot be journal-reverted.";
                case "bookmark.delete":
                    return "Delete bookmark '" +
                        OMNIX.Core.Tools.WordLane.ValidateBookmarkName(
                            CapabilityArgs.S(a, "name", "")) +
                        "'. Journal Reject can recreate it while the " +
                        "document text is unchanged.";
                case "comment.delete_all":
                    return "Delete ALL comments in the document " +
                        "(including replies and resolved state). This " +
                        "cannot be journal-reverted; only Word's own " +
                        "Undo can step back immediately after.";
                case "content_control.delete":
                {
                    string key = CapabilityArgs.S(a, "titleOrTag", "").Trim();
                    if (key.Length == 0)
                        throw new ArgumentException("titleOrTag is required.");
                    return "Delete content control '" + key + "'" +
                        (CapabilityArgs.B(a, "deleteContents", false)
                            ? " INCLUDING its contents" : "") +
                        ". This cannot be journal-reverted; only " +
                        "Word's own Undo can step back immediately after.";
                }
                case "table.delete_row":
                case "table.delete_column":
                    // Shared id, different hosts: PowerPoint names
                    // slide/shape/index and is journal-reversible
                    // (kind 10); Word uses the selection and is not.
                    if (CapabilityArgs.Has(a, "slide") ||
                        CapabilityArgs.Has(a, "shape"))
                        return "Delete table " +
                            (id == "table.delete_row" ? "row" : "column") +
                            " from the named slide/shape. Journal " +
                            "Reject can restore it while unchanged.";
                    return "Delete the selected table " +
                        (id == "table.delete_row" ? "row" : "column") +
                        " (selection must be inside exactly one). This " +
                        "cannot be journal-reverted; only Word's " +
                        "own Undo can step back immediately after.";
                case "hyperlink.remove_selection":
                    return "Remove every hyperlink in the current " +
                        "selection, keeping the visible text. This " +
                        "cannot be journal-reverted; only Word's own " +
                        "Undo can step back immediately after.";
                case "animation.clear":
                {
                    // No silent slide-1 default: slide.delete already
                    // refuses an implicit target, and clearing the
                    // wrong slide's animations is irreversible.
                    if (!CapabilityArgs.Has(a, "slide"))
                        throw new ArgumentException(
                            "animation.clear requires an explicit slide index.");
                    int slide = CapabilityArgs.I(a, "slide", 0, 1, 100000);
                    return "Remove ALL main-sequence animations from " +
                        "slide " + slide + ". This cannot be " +
                        "journal-reverted; only PowerPoint's own Undo " +
                        "can step back immediately after.";
                }
                default:
                    return null;
            }
        }
    }

    public static class ExcelCapabilityEngine
    {
        // Pre-confirmation safety preview (validates string-carrying
        // args, e.g. every validation.batch item source) without a
        // live Excel application; Prepare uses the same path.
        public static string SafetyPreviewDetail(string id, JObject a)
        {
            return CapabilityArgs.SafetyPreviewDetail(id, a);
        }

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
                Before=beforeText,After=afterDetail,
                ArgumentsJson=PinPreviewTarget(root,a,wb,target)};
        }

        // The preview resolves the target sheet from ActiveSheet for
        // display; without pinning, Apply re-resolved ActiveSheet, so
        // switching sheets (or workbooks) between preview and
        // approval silently retargeted the approved write. Pin the
        // resolved sheet into the approved arguments and record the
        // workbook identity Apply must still see.
        private static string PinPreviewTarget(JObject root,JObject a,Excel.Workbook wb,string target)
        {
            if(string.IsNullOrWhiteSpace(CapabilityArgs.S(a,"sheet","")) && target.Length>0)
                a["sheet"]=target;
            string fullName=null;
            try{ fullName=wb.FullName; }catch{ }
            // Identity hash, not the path: approved arguments are
            // journalled/exported and must not carry the full path.
            a["_pinnedWorkbook"]=JournalEntry.SessionPinKeyFor(
                string.IsNullOrWhiteSpace(fullName)?wb.Name:fullName);
            root["args"]=a;
            return root.ToString(Newtonsoft.Json.Formatting.None);
        }

        public static void Apply(Excel.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root); var a=CapabilityArgs.Args(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.Excel,id)) throw new ArgumentException("Unsupported Excel capability: "+id);
            var wb=app.ActiveWorkbook; if(wb==null) throw new InvalidOperationException("No active workbook.");
            string pinnedWorkbook=CapabilityArgs.S(a,"_pinnedWorkbook","");
            if(pinnedWorkbook.Length>0)
            {
                string fullName=null;
                try{ fullName=wb.FullName; }catch{ }
                if(!string.Equals(pinnedWorkbook,JournalEntry.SessionPinKeyFor(string.IsNullOrWhiteSpace(fullName)?wb.Name:fullName),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The active workbook changed since preview; nothing was applied. Re-run the capability so the preview names the workbook it will change.");
            }
            ExcelCapabilityPlan.ValidateFeatureArgs(id,a);
            // Sheet-batch items (cycle9): every item re-enters
            // this same Apply path (feature-arg validation,
            // pinned workbook, single-sheet apply + read-back),
            // so batching changes stage overhead only, never
            // semantics. Per-item best effort: one sheet's COM
            // failure must not strand the remaining sheets the
            // way a throw on item 3 of 10 would (separate
            // cosmetic stages each warned and continued); the
            // aggregate error names every failed sheet so the
            // monitor/stage warning stays exact.
            var sheetBatchItems = ExcelCapabilityPlan
                .IsSheetBatchCapability(id)
                ? a["items"] as JArray : null;
            if (sheetBatchItems != null)
            {
                var batchFailures =
                    new System.Collections.Generic.List<string>();
                foreach (var token in sheetBatchItems)
                {
                    var itemArgs = (JObject)((JObject)token)
                        .DeepClone();
                    if (pinnedWorkbook.Length > 0)
                        itemArgs["_pinnedWorkbook"] =
                            pinnedWorkbook;
                    try
                    {
                        Apply(app, new JObject
                        {
                            ["capability"] = id,
                            ["args"] = itemArgs
                        }.ToString(Newtonsoft.Json.Formatting.None));
                    }
                    catch (Exception ex)
                    {
                        batchFailures.Add(
                            CapabilityArgs.S(itemArgs, "sheet", "?") +
                            ": " + ex.Message);
                    }
                }
                if (batchFailures.Count > 0)
                    throw new InvalidOperationException(
                        id + " batch failed for " +
                        batchFailures.Count + "/" +
                        sheetBatchItems.Count + " sheet(s): " +
                        string.Join("; ", batchFailures) +
                        ". The other sheets were applied.");
                return;
            }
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
                    ExcelChangeSnapshot.StampSheetMarker(wb,name);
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
                case "validation.batch": {
                    // One compiled stage per sheet instead of one
                    // per column: every item re-enters this same
                    // Apply path (feature-arg validation, pinned
                    // workbook, single-range apply + read-back),
                    // so batching changes stage overhead only,
                    // never validation semantics. Items were
                    // validated up front by ValidateFeatureArgs,
                    // so a bad item cannot strand earlier items.
                    var batchItems=a["items"] as JArray;
                    if(batchItems==null||batchItems.Count<1||batchItems.Count>32) throw new ArgumentException("validation.batch items must contain 1-32 validations.");
                    // Per-item best effort (cycle12): items now
                    // span sheets in one compiled stage, so a
                    // COM failure on one sheet must neither
                    // strand later sheets unattempted nor hide
                    // behind a bare first-failure message. The
                    // aggregate names every failed
                    // sheet!address; replay converges
                    // (ReplaceValidation), so StageRunner's
                    // one retry re-applies safely.
                    var validationFailures=new System.Collections.Generic.List<string>();
                    foreach(var token in batchItems)
                    {
                        var item=token as JObject;
                        if(item==null) throw new ArgumentException("validation.batch items must be objects.");
                        string itemCapability=CapabilityArgs.S(item,"capability","").Trim().ToLowerInvariant();
                        var itemArgs=(JObject)item.DeepClone();
                        itemArgs.Remove("capability");
                        if(string.IsNullOrWhiteSpace(CapabilityArgs.S(itemArgs,"sheet",""))) itemArgs["sheet"]=CapabilityArgs.S(a,"sheet","");
                        if(pinnedWorkbook.Length>0) itemArgs["_pinnedWorkbook"]=pinnedWorkbook;
                        try
                        {
                            Apply(app,new JObject{["capability"]=itemCapability,["args"]=itemArgs}.ToString(Newtonsoft.Json.Formatting.None));
                        }
                        catch(Exception ex)
                        {
                            validationFailures.Add(
                                CapabilityArgs.S(itemArgs,"sheet","?")+"!"+
                                CapabilityArgs.S(itemArgs,"address","?")+
                                ": "+ex.Message);
                        }
                    }
                    if(validationFailures.Count>0)
                        throw new InvalidOperationException(
                            "validation.batch failed for "+
                            validationFailures.Count+"/"+
                            batchItems.Count+" validation(s): "+
                            string.Join("; ",validationFailures)+
                            ". The other validations were applied.");
                    break; }
                case "validation.list": { var r=range(); string src=OMNIX.Core.Security.OfficeWriteSafety.ValidateValidationListSource(CapabilityArgs.S(a,"source","")); bool ignoreBlank=!CapabilityArgs.Has(a,"ignoreBlank")||CapabilityArgs.B(a,"ignoreBlank",true); OfficeCapabilityExcel.ReplaceValidation(r, () => { r.Validation.Add(Excel.XlDVType.xlValidateList,Excel.XlDVAlertStyle.xlValidAlertStop,Excel.XlFormatConditionOperator.xlBetween,src); r.Validation.IgnoreBlank=ignoreBlank; r.Validation.InCellDropdown=true; }); if((Excel.XlDVType)r.Validation.Type!=Excel.XlDVType.xlValidateList||r.Validation.IgnoreBlank!=ignoreBlank) throw new InvalidOperationException("validation.list read-back verification failed."); break; }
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
                case "chart.create":
                {
                    var r = range();
                    string type = CapabilityArgs.S(a, "type", "column").Trim().ToLowerInvariant();
                    if (type != "column" && type != "bar" && type != "line" && type != "pie")
                        throw new ArgumentException("type must be column, bar, line or pie.");
                    // Selected-fields shape (analysis planner): plot
                    // ONLY categoryField + valueFields header columns.
                    // Without it the whole range is the source (legacy).
                    string categoryField = CapabilityArgs.S(a, "categoryField", "").Trim();
                    var valueFieldTokens = a["valueFields"] as Newtonsoft.Json.Linq.JArray;
                    if ((categoryField.Length == 0) != (valueFieldTokens == null))
                        throw new ArgumentException(
                            "chart.create needs categoryField and valueFields together, or neither.");
                    var valueFields = new System.Collections.Generic.List<string>();
                    if (valueFieldTokens != null)
                        foreach (var token in valueFieldTokens)
                            valueFields.Add(token.ToString().Trim());
                    int categoryColumn = -1;
                    var valueColumns = new System.Collections.Generic.List<int>();
                    if (valueFieldTokens != null)
                    {
                        if (valueFields.Count == 0 || valueFields.Count > 6)
                            throw new ArgumentException("chart needs 1..6 value fields.");
                        if (type == "pie" && valueFields.Count != 1)
                            throw new ArgumentException("a pie chart takes exactly one value field.");
                        if (Convert.ToInt64(r.Rows.Count) < 2)
                            throw new ArgumentException(
                                "chart source needs a header row plus at least one data row.");
                        // Resolve header names against the live first
                        // row; a renamed/missing header fails closed
                        // instead of plotting the wrong columns.
                        var headers = new System.Collections.Generic.Dictionary<string, int>(
                            StringComparer.OrdinalIgnoreCase);
                        for (int c = 1; c <= Convert.ToInt32(r.Columns.Count); c++)
                        {
                            string header = Convert.ToString(
                                ((Excel.Range)r.Cells[1, c]).Text).Trim();
                            if (header.Length > 0 && !headers.ContainsKey(header))
                                headers[header] = c;
                        }
                        if (!headers.TryGetValue(categoryField, out categoryColumn))
                            throw new InvalidOperationException(
                                "chart categoryField '" + categoryField +
                                "' is not a header in the source range; re-inspect the sheet.");
                        foreach (string field in valueFields)
                        {
                            int column;
                            if (!headers.TryGetValue(field, out column))
                                throw new InvalidOperationException(
                                    "chart value field '" + field +
                                    "' is not a header in the source range; re-inspect the sheet.");
                            if (column == categoryColumn)
                                throw new ArgumentException(
                                    "chart categoryField cannot also be a value field.");
                            if (valueColumns.Contains(column))
                                throw new ArgumentException(
                                    "duplicate chart value field: " + field);
                            valueColumns.Add(column);
                        }
                    }
                    var chartObjects = (Excel.ChartObjects)sheet().ChartObjects();
                    string chartName = CapabilityArgs.S(a, "name", "").Trim();
                    if (chartName.Length == 0)
                    {
                        int suffix = chartObjects.Count + 1;
                        chartName = "Chart" + suffix;
                        while (true)
                        {
                            bool taken = false;
                            foreach (Excel.ChartObject existing in chartObjects)
                                if (string.Equals(existing.Name, chartName, StringComparison.OrdinalIgnoreCase)) taken = true;
                            if (!taken) break;
                            chartName = "Chart" + (++suffix);
                        }
                    }
                    foreach (Excel.ChartObject existing in chartObjects)
                        if (string.Equals(existing.Name, chartName, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("A chart named '" + chartName + "' already exists on this sheet.");
                    double chartLeft = Convert.ToDouble(r.Left) + Convert.ToDouble(r.Width) + 20d;
                    double chartTop = Convert.ToDouble(r.Top);
                    var co = (Excel.ChartObject)chartObjects.Add(chartLeft, chartTop, 420d, 260d);
                    try
                    {
                        co.Name = chartName;
                        co.Chart.ChartType = type == "line" ? Excel.XlChartType.xlLine
                            : type == "pie" ? Excel.XlChartType.xlPie
                            : type == "bar" ? Excel.XlChartType.xlBarClustered
                            : Excel.XlChartType.xlColumnClustered;
                        if (valueFieldTokens == null)
                        {
                            co.Chart.SetSourceData(r);
                        }
                        else
                        {
                            var series = (Excel.SeriesCollection)co.Chart.SeriesCollection();
                            while (series.Count > 0) series.Item(1).Delete();
                            int firstDataRow = r.Row + 1;
                            int lastDataRow = r.Row + Convert.ToInt32(r.Rows.Count) - 1;
                            Excel.Range categories = sheet().Range[
                                sheet().Cells[firstDataRow, r.Column + categoryColumn - 1],
                                sheet().Cells[lastDataRow, r.Column + categoryColumn - 1]];
                            foreach (int column in valueColumns)
                            {
                                var item = (Excel.Series)series.NewSeries();
                                item.Name = "=" + ((Excel.Range)r.Cells[1, column]).Address[true, true, Excel.XlReferenceStyle.xlA1, true];
                                item.Values = sheet().Range[
                                    sheet().Cells[firstDataRow, r.Column + column - 1],
                                    sheet().Cells[lastDataRow, r.Column + column - 1]];
                                item.XValues = categories;
                            }
                            if (series.Count != valueColumns.Count)
                                throw new InvalidOperationException(
                                    "chart.create series read-back verification failed.");
                        }
                        string title = CapabilityArgs.S(a, "title", "");
                        if (title.Length > 0) { co.Chart.HasTitle = true; co.Chart.ChartTitle.Text = title; }
                    }
                    catch { try { co.Delete(); } catch { } throw; }
                    if (!string.Equals(co.Name, chartName, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("chart.create read-back verification failed.");
                    try { co.Activate(); } catch { }
                    break;
                }
                case "chart.delete": { string n=CapabilityArgs.S(a,"name","").Trim(); if(n.Length==0) throw new ArgumentException("name is required."); Excel.ChartObject co=null; try{ co=(Excel.ChartObject)sheet().ChartObjects(n); }catch(System.Runtime.InteropServices.COMException){ throw new InvalidOperationException("Chart not found on this sheet: "+n); } co.Delete(); foreach(Excel.ChartObject existing in (Excel.ChartObjects)sheet().ChartObjects()) if(string.Equals(existing.Name,n,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("chart.delete read-back verification failed."); break; }
                case "chart.title": { string n=CapabilityArgs.S(a,"name","").Trim(); if(n.Length==0) throw new ArgumentException("name is required."); Excel.Chart ch=null; try{ ch=((Excel.ChartObject)sheet().ChartObjects(n)).Chart; }catch(System.Runtime.InteropServices.COMException){ throw new InvalidOperationException("Chart not found on this sheet: "+n); } string title=CapabilityArgs.S(a,"title",""); ch.HasTitle=true; ch.ChartTitle.Text=title; if(!string.Equals(ch.ChartTitle.Text,title,StringComparison.Ordinal)) throw new InvalidOperationException("chart.title read-back verification failed."); break; }
                case "page.orientation": { if(!CapabilityArgs.Has(a,"orientation")) throw new ArgumentException("orientation is required (portrait or landscape)."); string o=CapabilityArgs.S(a,"orientation","portrait").Trim().ToLowerInvariant(); if(o!="portrait"&&o!="landscape") throw new ArgumentException("orientation must be portrait or landscape."); var setup=sheet().PageSetup; var expected=o=="landscape"?Excel.XlPageOrientation.xlLandscape:Excel.XlPageOrientation.xlPortrait; PageSetupGuard.Execute("execute_office_capability","page_setup",sheet().Name,"unknown",id,true,new[]{new PageSetupSpec("Orientation",PageSetupValue.Enum,expected,()=>setup.Orientation,v=>setup.Orientation=(Excel.XlPageOrientation)v)}); break; }
                case "page.fit": {
                    // Guarded fit: Wide/Tall first, Zoom=false
                    // (FitToPage proxy; no PageSetup.FitToPage in
                    // the PIA) last. A rejected FitToPagesTall
                    // warns and keeps Wide+Zoom instead of rolling
                    // the whole fit back (Ali's Excel).
                    if (!CapabilityArgs.Has(a, "pagesWide") && !CapabilityArgs.Has(a, "pagesTall"))
                        throw new ArgumentException("set at least one of pagesWide, pagesTall.");
                    var setup = sheet().PageSetup;
                    var specs = new System.Collections.Generic.List<PageSetupSpec>();
                    if (CapabilityArgs.Has(a, "pagesWide")) specs.Add(new PageSetupSpec("FitToPagesWide", PageSetupValue.Int, CapabilityArgs.I(a, "pagesWide", 1, 1, 100), () => setup.FitToPagesWide, v => setup.FitToPagesWide = Convert.ToInt32(v)));
                    if (CapabilityArgs.Has(a, "pagesTall")) specs.Add(new PageSetupSpec("FitToPagesTall", PageSetupValue.Int, CapabilityArgs.I(a, "pagesTall", 0, 0, 100), () => setup.FitToPagesTall, v => setup.FitToPagesTall = Convert.ToInt32(v)));
                    specs.Add(new PageSetupSpec("Zoom", PageSetupValue.Bool, false, () => setup.Zoom, v => setup.Zoom = v));
                    System.Collections.Generic.List<string> fitFailed;
                    PageSetupGuard.ExecuteCosmeticBatched("execute_office_capability", "page_setup", sheet().Name, "unknown", specs, out fitFailed);
                    var fitHard = fitFailed.FindAll(f => f != "FitToPagesTall");
                    if (fitHard.Count > 0)
                        throw new InvalidOperationException("page.fit failed for: " + string.Join(", ", fitHard.ToArray()));
                    break;
                }
                case "print_area.set": { var setup=sheet().PageSetup; string address=ExcelCapabilityPlan.PrintAreaAddress(a); PageSetupGuard.Execute("execute_office_capability","page_setup",sheet().Name,address,id,true,new[]{new PageSetupSpec("PrintArea",PageSetupValue.Range,address,()=>setup.PrintArea,v=>setup.PrintArea=Convert.ToString(v))}); break; }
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

        /// <summary>Hash of a revision's FULL range text in bounded
        /// slices: the display text is capped at 400 chars, and a
        /// key over only that prefix let a revision differing after
        /// char 400 pass the identity guard.</summary>
        private static string RevisionTextHash(Word.Range range)
        {
            var chunks = new List<string>();
            int start = range.Start, end = range.End;
            for (int at = start; at < end; at += 4000)
            {
                var slice = range.Duplicate;
                slice.Start = at;
                slice.End = Math.Min(end, at + 4000);
                chunks.Add(slice.Text ?? "");
            }
            if (chunks.Count == 0) chunks.Add("");
            return WordReview.HashTextChunks(chunks);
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
                    try { info.FormatDescription = revision.FormatDescription; } catch { }
                    try
                    {
                        info.DateText = revision.Date.ToString(
                            "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    }
                    catch { }
                    try
                    {
                        var range = revision.Range;
                        info.Start = range.Start;
                        info.End = range.End;
                        try { info.StoryType = (int)range.StoryType; info.Story = StoryName(range.StoryType); } catch { }
                        // Bound before materializing: a deleted chapter is
                        // one revision with a huge range.
                        var bounded = range.Duplicate;
                        if (bounded.End > bounded.Start + 400)
                            bounded.End = bounded.Start + 400;
                        info.Text = bounded.Text ?? "";
                        info.TextHash = RevisionTextHash(range);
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
                try { info.FormatDescription = revision.FormatDescription; } catch { }
                try
                {
                    info.DateText = revision.Date.ToString(
                        "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                }
                catch { }
                try
                {
                    var range = revision.Range;
                    info.Start = range.Start;
                    info.End = range.End;
                    try { info.StoryType = (int)range.StoryType; info.Story = StoryName(range.StoryType); } catch { }
                    var bounded = range.Duplicate;
                    if (bounded.End > bounded.Start + 400)
                        bounded.End = bounded.Start + 400;
                    info.Text = bounded.Text ?? "";
                    info.TextHash = RevisionTextHash(range);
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
                if (range.Hyperlinks.Count > 0) return "it contains a hyperlink";
                if (range.Bookmarks.Count > 0) return "it contains a bookmark";
                if (range.Footnotes.Count > 0) return "it contains a footnote";
                if (range.Endnotes.Count > 0) return "it contains an endnote";
                if (range.Comments.Count > 0) return "it contains a comment";
                if (range.ContentControls.Count > 0) return "it contains a content control";
                if (range.OMaths.Count > 0) return "it contains an equation";
                if (range.ShapeRange.Count > 0) return "it contains a floating shape";
                // Reject restores Range.Text only: multiple
                // paragraphs or mixed runs (wdUndefined 9999999
                // size/bold/italic/colour, empty font name) come
                // back flattened into one paragraph/format, so
                // preview/journal must not claim reversible.
                string textBlocker =
                    WordReview.HeaderFooterTextBlocker(before);
                if (textBlocker != null) return textBlocker;
                if (range.Paragraphs.Count > 1)
                    return "it spans multiple paragraphs, whose " +
                        "formatting Reject cannot restore";
                if (!string.IsNullOrEmpty(before))
                {
                    var font = range.Font;
                    if (font.Size >= 1000 || font.SizeBi >= 1000 ||
                        (font.Bold != -1 && font.Bold != 0) ||
                        (font.BoldBi != -1 && font.BoldBi != 0) ||
                        (font.Italic != -1 && font.Italic != 0) ||
                        string.IsNullOrEmpty(font.Name) ||
                        string.IsNullOrEmpty(font.NameBi) ||
                        (int)font.Color == 9999999 ||
                        (int)range.ParagraphFormat.Alignment == 9999999)
                        return "it has mixed formatting, which " +
                            "Reject cannot restore";
                    // Rich runs (db0437d27): the aggregate
                    // font above cannot see one underlined/
                    // highlighted/superscript/all-caps word,
                    // so such a header was claimed reversible
                    // and Reject flattened it. Sign every
                    // character; more than one distinct run
                    // (or an unreadable/over-cap range) blocks.
                    string richBlocker =
                        HeaderFooterRichRunBlocker(range);
                    if (richBlocker != null) return richBlocker;
                }
            }
            catch { return "its contents could not be inspected"; }
            if ((before ?? "").Length > 20000 || (after ?? "").Length > 20000)
                return "the text exceeds the journal snapshot cap";
            return null;
        }
        /// <summary>Why a header/footer's character runs are
        /// not one uniform run Reject can restore as plain
        /// text, or null when they are (db0437d27). The final
        /// paragraph mark is not a run. Unreadable particles
        /// and the character cap fail closed.</summary>
        private static string HeaderFooterRichRunBlocker(
            Word.Range range)
        {
            try
            {
                int charCount = range.Characters.Count;
                if (charCount > 20000)
                    return "the text exceeds the journal " +
                        "snapshot cap";
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                string firstKey = null;
                foreach (Word.Range character in range.Characters)
                {
                    string text = character.Text ?? "";
                    if (text == "\r" || text == "\a") continue;
                    var font = character.Font;
                    string key = string.Join(",", new[]
                    {
                        font.Bold.ToString(inv),
                        font.Italic.ToString(inv),
                        font.Size.ToString("F2", inv),
                        font.Name ?? "",
                        ((int)font.Color).ToString(inv),
                        ((int)font.Underline).ToString(inv),
                        ((int)character.HighlightColorIndex)
                            .ToString(inv),
                        font.StrikeThrough.ToString(inv),
                        font.Superscript.ToString(inv),
                        font.Subscript.ToString(inv),
                        font.AllCaps.ToString(inv),
                        font.SmallCaps.ToString(inv),
                        font.Hidden.ToString(inv),
                        font.DoubleStrikeThrough.ToString(inv),
                        font.Emboss.ToString(inv),
                        font.Engrave.ToString(inv),
                        font.Outline.ToString(inv),
                        font.Shadow.ToString(inv),
                        font.SizeBi.ToString("F2", inv),
                        font.BoldBi.ToString(inv),
                        font.ItalicBi.ToString(inv),
                        font.NameBi ?? "",
                        font.NameAscii ?? "",
                        font.NameOther ?? "",
                        font.NameFarEast ?? "",
                        ((int)font.UnderlineColor).ToString(inv),
                        font.Kerning.ToString("F2", inv),
                        font.Spacing.ToString("F2", inv),
                        font.Scaling.ToString(inv),
                        font.Position.ToString(inv),
                        // Language/proofing (db0807d27): mixed
                        // LanguageID/LanguageIDBi/NoProofing
                        // probed uniform and Reject flattened
                        // the Dari/Arabic proofing language.
                        ((int)character.LanguageID).ToString(inv),
                        ((int)((dynamic)character).LanguageIDBi)
                            .ToString(inv),
                        character.NoProofing.ToString(inv)
                    });
                    if (firstKey == null) firstKey = key;
                    else if (key != firstKey)
                        return "it has mixed formatting, which " +
                            "Reject cannot restore";
                }
                return null;
            }
            catch { return "its contents could not be inspected"; }
        }

        /// <summary>Encoded uniform format of a single-paragraph
        /// header/footer (db0507d27), or null when mixed/
        /// unreadable: style, paragraph format and font
        /// particles in WordReview.HeaderFooterFormatEncode
        /// order. The aggregate font must be uniform (the
        /// paragraph mark included): a bold text with a plain
        /// paragraph mark reads mixed here and capture stays
        /// evidence-only instead of restoring a guessed look.</summary>
        public static string HeaderFooterUniformFormat(
            Word.Range range)
        {
            try
            {
                if (range == null ||
                    range.Paragraphs.Count != 1)
                    return null;
                var para = range.Paragraphs[1];
                var format = para.Format;
                var font = range.Font;
                if (font.Size >= 1000 || font.SizeBi >= 1000 ||
                    font.Size <= 0 || font.SizeBi <= 0 ||
                    (font.Bold != -1 && font.Bold != 0) ||
                    (font.BoldBi != -1 && font.BoldBi != 0) ||
                    (font.Italic != -1 && font.Italic != 0) ||
                    (font.ItalicBi != -1 && font.ItalicBi != 0) ||
                    string.IsNullOrEmpty(font.Name) ||
                    string.IsNullOrEmpty(font.NameBi) ||
                    (int)font.Color == 9999999 ||
                    (int)font.UnderlineColor == 9999999 ||
                    (int)range.HighlightColorIndex == 9999999 ||
                    (int)format.Alignment == 9999999)
                    return null;
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                var style = para.get_Style() as Word.Style;
                string[] particles =
                {
                    style == null ? "" : style.NameLocal ?? "",
                    ((int)format.Alignment).ToString(inv),
                    ((int)format.ReadingOrder).ToString(inv),
                    format.SpaceBefore.ToString("F2", inv),
                    format.SpaceAfter.ToString("F2", inv),
                    ((int)format.LineSpacingRule).ToString(inv),
                    format.LineSpacing.ToString("F2", inv),
                    format.LeftIndent.ToString("F2", inv),
                    format.RightIndent.ToString("F2", inv),
                    format.FirstLineIndent.ToString("F2", inv),
                    format.KeepWithNext.ToString(inv),
                    format.KeepTogether.ToString(inv),
                    format.PageBreakBefore.ToString(inv),
                    format.WidowControl.ToString(inv),
                    ((int)para.OutlineLevel).ToString(inv),
                    format.SpaceBeforeAuto.ToString(inv),
                    format.SpaceAfterAuto.ToString(inv),
                    font.Name ?? "",
                    font.NameBi ?? "",
                    font.NameAscii ?? "",
                    font.NameOther ?? "",
                    font.NameFarEast ?? "",
                    font.Size.ToString("F2", inv),
                    font.SizeBi.ToString("F2", inv),
                    font.Bold.ToString(inv),
                    font.BoldBi.ToString(inv),
                    font.Italic.ToString(inv),
                    font.ItalicBi.ToString(inv),
                    ((int)font.Color).ToString(inv),
                    ((int)font.Underline).ToString(inv),
                    ((int)font.UnderlineColor).ToString(inv),
                    ((int)range.HighlightColorIndex)
                        .ToString(inv),
                    font.StrikeThrough.ToString(inv),
                    font.DoubleStrikeThrough.ToString(inv),
                    font.Superscript.ToString(inv),
                    font.Subscript.ToString(inv),
                    font.AllCaps.ToString(inv),
                    font.SmallCaps.ToString(inv),
                    font.Hidden.ToString(inv),
                    font.Emboss.ToString(inv),
                    font.Engrave.ToString(inv),
                    font.Outline.ToString(inv),
                    font.Shadow.ToString(inv),
                    font.Kerning.ToString("F2", inv),
                    font.Spacing.ToString("F2", inv),
                    font.Scaling.ToString(inv),
                    font.Position.ToString(inv),
                    ((int)range.LanguageID).ToString(inv),
                    range.NoProofing.ToString(inv),
                    // Complex-script proofing language
                    // (db0807d27): LanguageID alone left the
                    // Dari/Arabic runs' language unrestored.
                    ((int)((dynamic)range).LanguageIDBi).ToString(inv)
                };
                return WordReview.HeaderFooterFormatEncode(
                    particles);
            }
            catch { return null; }
        }

        /// <summary>Apply encoded uniform-format particles back
        /// onto a header/footer range (db0507d27). False on a
        /// malformed encoding or any COM failure: the caller
        /// reports the revert failed instead of claiming the
        /// rich look came back when it did not.</summary>
        public static bool RestoreHeaderFooterFormat(
            Word.Range range, string encoded)
        {
            string[] p;
            if (range == null ||
                !WordReview.TryHeaderFooterFormatDecode(
                    encoded, out p))
                return false;
            var inv = System.Globalization.CultureInfo
                .InvariantCulture;
            Func<int, int> i = index =>
                int.Parse(p[index], inv);
            Func<int, float> f = index =>
                float.Parse(p[index], inv);
            try
            {
                if (range.Paragraphs.Count != 1) return false;
                var para = range.Paragraphs[1];
                if (!string.IsNullOrEmpty(p[0]))
                    para.set_Style((object)p[0]);
                var format = para.Format;
                format.Alignment =
                    (Word.WdParagraphAlignment)i(1);
                format.ReadingOrder =
                    (Word.WdReadingOrder)i(2);
                format.SpaceBefore = f(3);
                format.SpaceAfter = f(4);
                format.LineSpacingRule =
                    (Word.WdLineSpacing)i(5);
                format.LineSpacing = f(6);
                format.LeftIndent = f(7);
                format.RightIndent = f(8);
                format.FirstLineIndent = f(9);
                format.KeepWithNext = i(10);
                format.KeepTogether = i(11);
                format.PageBreakBefore = i(12);
                format.WidowControl = i(13);
                para.OutlineLevel =
                    (Word.WdOutlineLevel)i(14);
                format.SpaceBeforeAuto = i(15);
                format.SpaceAfterAuto = i(16);
                var font = range.Font;
                if (!string.IsNullOrEmpty(p[17]))
                    font.Name = p[17];
                if (!string.IsNullOrEmpty(p[18]))
                    font.NameBi = p[18];
                if (!string.IsNullOrEmpty(p[19]))
                    font.NameAscii = p[19];
                if (!string.IsNullOrEmpty(p[20]))
                    font.NameOther = p[20];
                if (!string.IsNullOrEmpty(p[21]))
                    font.NameFarEast = p[21];
                if (f(22) > 0 && f(22) < 1000)
                    font.Size = f(22);
                if (f(23) > 0 && f(23) < 1000)
                    font.SizeBi = f(23);
                font.Bold = i(24);
                font.BoldBi = i(25);
                font.Italic = i(26);
                font.ItalicBi = i(27);
                font.Color = (Word.WdColor)i(28);
                font.Underline = (Word.WdUnderline)i(29);
                // Dormant black (db0707d27): UnderlineColor 0
                // with no underline means none set, never
                // write it back as explicit black; the
                // caller's re-capture proves the none state.
                if (WordReview.UnderlineColorShouldWrite(i(29), i(30)))
                    font.UnderlineColor = (Word.WdColor)i(30);
                range.HighlightColorIndex =
                    (Word.WdColorIndex)i(31);
                font.StrikeThrough = i(32);
                font.DoubleStrikeThrough = i(33);
                font.Superscript = i(34);
                font.Subscript = i(35);
                font.AllCaps = i(36);
                font.SmallCaps = i(37);
                font.Hidden = i(38);
                font.Emboss = i(39);
                font.Engrave = i(40);
                font.Outline = i(41);
                font.Shadow = i(42);
                font.Kerning = f(43);
                font.Spacing = f(44);
                font.Scaling = i(45);
                font.Position = i(46);
                range.LanguageID = (Word.WdLanguageID)i(47);
                range.NoProofing = i(48);
                // Legacy 49-particle entries never captured
                // LanguageIDBi; restore only what was captured.
                if (p.Length > 49)
                    ((dynamic)range).LanguageIDBi =
                        (Word.WdLanguageID)i(49);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Page-setup fingerprint of a section (see
        /// WordReview.SectionIdentityMatches). Null when unreadable:
        /// capture then stays evidence-only, never guessed. One
        /// shared implementation: preview and capture must agree
        /// on readability, or preview promises a Reject the
        /// journal will not offer.</summary>
        public static string SectionFingerprint(Word.Section section)
        {
            try
            {
                var setup = section.PageSetup;
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                return string.Join("|", new[]
                {
                    ((int)setup.SectionStart).ToString(inv),
                    setup.PageWidth.ToString("0.0", inv),
                    setup.PageHeight.ToString("0.0", inv),
                    ((int)setup.Orientation).ToString(inv),
                    setup.TopMargin.ToString("0.0", inv),
                    setup.BottomMargin.ToString("0.0", inv),
                    setup.LeftMargin.ToString("0.0", inv),
                    setup.RightMargin.ToString("0.0", inv),
                    setup.HeaderDistance.ToString("0.0", inv),
                    setup.FooterDistance.ToString("0.0", inv),
                    setup.DifferentFirstPageHeaderFooter
                        .ToString(inv),
                    setup.OddAndEvenPagesHeaderFooter.ToString(inv),
                    // Gutter/mirror/vertical alignment/columns are
                    // section identity too: editing them kept the
                    // same fingerprint, so header/footer revert
                    // wrote into a section whose layout had moved.
                    setup.Gutter.ToString("0.0", inv),
                    ((int)setup.GutterPos).ToString(inv),
                    setup.MirrorMargins.ToString(inv),
                    ((int)setup.VerticalAlignment).ToString(inv),
                    setup.TwoPagesOnOne.ToString(inv),
                    setup.TextColumns.Count.ToString(inv),
                    setup.LineNumbering.Active.ToString(inv),
                    // Paper size can change with identical page
                    // dimensions (custom vs named), column line/
                    // spacing and line-numbering detail are layout
                    // identity too.
                    ((int)setup.PaperSize).ToString(inv),
                    Convert.ToString(setup.TextColumns.LineBetween, inv),
                    Convert.ToString(setup.TextColumns.EvenlySpaced, inv),
                    setup.TextColumns.Spacing.ToString("0.0", inv),
                    setup.TextColumns.Width.ToString("0.0", inv),
                    setup.LineNumbering.CountBy.ToString(inv),
                    setup.LineNumbering.StartingNumber.ToString(inv),
                    setup.LineNumbering.DistanceFromText
                        .ToString("0.0", inv),
                    ((int)setup.LineNumbering.RestartMode)
                        .ToString(inv),
                    // Endnote suppression, section reading
                    // direction (RTL sections), layout mode and
                    // the character/line grid are section identity
                    // too: flipping any kept the same fingerprint.
                    Convert.ToString(setup.SuppressEndnotes, inv),
                    Convert.ToString(setup.SectionDirection, inv),
                    Convert.ToString(setup.LayoutMode, inv),
                    setup.CharsLine.ToString("0.0", inv),
                    setup.LinesPage.ToString("0.0", inv)
                });
            }
            catch { return null; }
        }

    }

    public static class WordCapabilityEngine
    {
        public static WritePreview Prepare(Word.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.Word,id)) throw new ArgumentException("Unsupported Word capability: "+id);
            ExcelCapabilityPlan.ValidateHostArgs("word",id,CapabilityArgs.Args(root));
            string detail=CapabilityArgs.SafetyPreviewDetail(id,CapabilityArgs.Args(root)) ?? OfficeCapabilityMedia.DescribePreview(HostType.Word,id,CapabilityArgs.Args(root));
            var doc=CapabilityArgs.ActiveWordDocument(app); if(doc==null) throw new InvalidOperationException("No active Word document.");
            OfficeCapabilityWordLane.RequireWritable(doc);
            if(id=="paragraph.write")
            {
                var args=CapabilityArgs.Args(root); WordParagraphWriter.Prepare(doc,args);
                string text=(string)args["text"];
                // Parse, don't cast: paragraph may be "۲" / 2.0.
                int paragraphIndex=WordParagraphWriter.ParagraphIndex(args);
                return new WritePreview { ToolName=ToolNames.ExecuteOfficeCapability, Title="Word — paragraph "+paragraphIndex,
                    TitleFa="Word — پاراگراف "+Localization.BidiText.LocalizeDigits(paragraphIndex.ToString(), true),
                    SummaryEn="Write paragraph " + paragraphIndex + " in Word",
                    SummaryFa="نوشتن پاراگراف "+Localization.BidiText.LocalizeDigits(paragraphIndex.ToString(), true)+" در Word",
                    DetailsEn="Before: guarded paragraph target in "+doc.Name+"; inspected expectedBefore must match or the requested text must already exist.\nAfter — exact changes: "+(string)args["role"]+": "+(text.Length>160?PowerPointFidelity.TruncateSafe(text,160)+"…":text),
                    DetailsFa="قبل: هدف پاراگراف محافظت‌شده در "+doc.Name+"؛ متن مورد انتظار بررسی‌شده باید یکی باشد یا متن خواسته‌شده از پیش موجود باشد.\nبعد — تغییرات دقیق: "+(string)args["role"]+": "+(text.Length>160?PowerPointFidelity.TruncateSafe(text,160)+"…":text),
                    Before="Guarded paragraph target in "+doc.Name+"; inspected expectedBefore must match or the requested text must already exist.",
                    After=(string)args["role"]+": "+(text.Length>160?PowerPointFidelity.TruncateSafe(text,160)+"…":text), ArgumentsJson=json };
            }
            // Lane arguments validate before confirmation even when the
            // shared header/footer preview renders the approval text.
            if (WordLane.IsLaneCapability(id)) WordLane.PreviewText(id, CapabilityArgs.Args(root));
            var reviewPreview = ReviewPreview(app, doc, id, CapabilityArgs.Args(root), json);
            if (reviewPreview != null) return reviewPreview;
            string lanePreview = OfficeCapabilityWordLane.DescribePreview(app, doc, id, CapabilityArgs.Args(root));
            if (lanePreview != null && id == "comment.delete_one")
            {
                // Pin the exact previewed comment (author + full-text
                // hash + count) into the approved arguments: an
                // author-only/substring guard would pass a different
                // comment that shifted into the index meanwhile.
                var pinArgs = CapabilityArgs.Args(root);
                int commentIndex = WordLane.GuardIndex(pinArgs, "index");
                var pinned = doc.Comments[commentIndex];
                pinArgs["_expectedCommentHash"] = WordLane.CommentPinHash(
                    pinned.Author,
                    OfficeCapabilityWordLane.CommentPinTextOf(pinned));
                pinArgs["_expectedCommentCount"] = doc.Comments.Count;
                root["args"] = pinArgs;
                json = root.ToString(Newtonsoft.Json.Formatting.None);
            }
            if (lanePreview != null && (id == "table.delete" ||
                id == "footnote.delete" || id == "endnote.delete"))
            {
                // Pin the exact previewed irreversible target:
                // apply re-resolves from the live selection, so a
                // click into another table/note during
                // confirmation must not delete that one instead.
                var pinArgs = CapabilityArgs.Args(root);
                var sel = app.Selection;
                if (id == "table.delete")
                {
                    var table = sel.Tables[1];
                    // Full table text: hashing only the first
                    // cell let an edit in any other cell during
                    // confirmation pass the irreversible delete.
                    pinArgs["_expectedTargetHash"] =
                        WordLane.CommentPinHash(
                            OfficeCapabilityWordLane
                                .TargetPinIdentity("table",
                                    table.Range.Start,
                                    table.Rows.Count + "x" +
                                        table.Columns.Count,
                                    doc.Tables.Count),
                            table.Range.Text ?? "");
                }
                else
                {
                    bool footnote = id == "footnote.delete";
                    var noteRange = footnote
                        ? sel.Range.Footnotes[1].Range
                        : sel.Range.Endnotes[1].Range;
                    pinArgs["_expectedTargetHash"] =
                        WordLane.CommentPinHash(
                            OfficeCapabilityWordLane
                                .TargetPinIdentity(id,
                                    noteRange.Start, "",
                                    footnote ? doc.Footnotes.Count
                                        : doc.Endnotes.Count),
                            noteRange.Text ?? "");
                }
                root["args"] = pinArgs;
                json = root.ToString(Newtonsoft.Json.Formatting.None);
            }
            if (lanePreview != null && (id == "selection.direction" ||
                id == "hyperlink.bookmark"))
            {
                // Pin the exact previewed selection: apply
                // re-resolves from the live selection, so a
                // click elsewhere during confirmation must not
                // reformat/link that text instead.
                var pinArgs = CapabilityArgs.Args(root);
                var sel = app.Selection;
                pinArgs["_expectedTargetHash"] =
                    WordLane.CommentPinHash(
                        OfficeCapabilityWordLane
                            .SelectionPinIdentity(id, sel.Start,
                                sel.End,
                                (int)sel.Range.StoryType),
                        OfficeCapabilityWordLane
                            .SelectionPinText(sel));
                root["args"] = pinArgs;
                json = root.ToString(Newtonsoft.Json.Formatting.None);
            }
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
                // Every header/footer story (primary, first-page,
                // even-page) writes CleanField text; the preview
                // (and snapshot) must show that exact text, and
                // control/bidi text is refused before confirmation.
                string after = WordReview.AppliedHeaderFooterText(id,
                    CapabilityArgs.RequiredText(a));
                // Identity reads fail closed into the blocker:
                // capture guards them (HeaderFooterIdentityBlocker
                // / SectionFingerprint return evidence-only), so
                // preview reading PageSetup/LinkToPrevious raw
                // either threw out of the approval preview or
                // promised Reject for an evidence-only entry.
                bool linkToPrevious = false, oddEven = false,
                    differentFirst = false;
                string identityBlocker = null;
                if (target != null)
                {
                    try
                    {
                        linkToPrevious = target.LinkToPrevious;
                        differentFirst = section.PageSetup
                            .DifferentFirstPageHeaderFooter != 0;
                        oddEven = section.PageSetup
                            .OddAndEvenPagesHeaderFooter != 0;
                    }
                    catch
                    {
                        identityBlocker =
                            "its section identity could not be read";
                    }
                }
                string blocker = target == null ? "the section could not be resolved" :
                    WordReviewCom.HeaderFooterSnapshotBlocker(doc, target.Range, before, after) ??
                    identityBlocker ??
                    // Linked-to-previous / enabling Odd-Even or
                    // Different First Page makes the snapshot
                    // evidence-only; preview must not promise
                    // Reject the journal will not offer.
                    WordReview.HeaderFooterIdentityBlocker(
                        linkToPrevious, id, differentFirst, oddEven) ??
                    // Capture also stays evidence-only when the
                    // section fingerprint is unreadable.
                    (WordReviewCom.SectionFingerprint(section) == null
                        ? "its section identity could not be read"
                        : null) ??
                    // Capture also stays evidence-only when
                    // the uniform before-format cannot be read
                    // (db0507d27); preview must not promise a
                    // Reject the journal will not offer.
                    (WordReviewCom.HeaderFooterUniformFormat(
                            target.Range) == null
                        ? "its formatting could not be captured"
                        : null);
                var notes = new List<string>();
                if (target != null && linkToPrevious)
                    notes.Add("This " + story + " is linked to the previous section; editing it affects every linked section.");
                if (id.EndsWith("first_page", StringComparison.Ordinal))
                    notes.Add("Applying also enables Different First Page for this section (that setting is not journal-reverted).");
                if (id.EndsWith("even_page", StringComparison.Ordinal))
                    notes.Add("Applying also enables Different Odd/Even Headers for this section (that setting is not journal-reverted).");
                notes.Add(blocker == null
                    ? "Journal Reject can restore the current text."
                    : "Journal Reject cannot restore this " + story + " because " + blocker + ".");
                // Pin the previewed section/story/before-state
                // into the approved arguments: apply re-resolves
                // the live selection, so a click into another
                // section during confirmation must not write it.
                // Pin only identity that was actually read; a
                // guessed pin would refuse apply on flags preview
                // never saw (blocker above already says Reject
                // cannot restore).
                if (target != null && identityBlocker == null)
                {
                    var pinRoot = JObject.Parse(json);
                    var pinArgs = CapabilityArgs.Args(pinRoot);
                    pinArgs["_expectedHeaderFooterPin"] =
                        WordReview.HeaderFooterPin(section.Index,
                            story, before, linkToPrevious,
                            oddEven, differentFirst);
                    pinRoot["args"] = pinArgs;
                    json = pinRoot.ToString(
                        Newtonsoft.Json.Formatting.None);
                }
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
                if (replace.Length > WordReview.MaxReplaceChars)
                    throw new ArgumentException(
                        "replace exceeds Word's " + WordReview.MaxReplaceChars +
                        "-character Replacement limit; split the replacement.");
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
                // Pin the listed count into the approved arguments:
                // apply refuses if revisions arrived/left meanwhile.
                var pinnedRoot = CapabilityArgs.Obj(json);
                var pinnedArgs = CapabilityArgs.Args(pinnedRoot);
                pinnedArgs["_expectedCount"] = total;
                pinnedRoot["args"] = pinnedArgs;
                json = pinnedRoot.ToString(
                    Newtonsoft.Json.Formatting.None);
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
            ExcelCapabilityPlan.ValidateHostArgs("word",id,a);
            var doc=CapabilityArgs.ActiveWordDocument(app); if(doc==null) throw new InvalidOperationException("No active Word document."); var sel=app.Selection;
            OfficeCapabilityWordLane.RequireWritable(doc);
            Func<Word.Table> table=()=> { if(sel.Tables.Count<1) throw new InvalidOperationException("Selection is not inside a table."); return sel.Tables[1]; };
            switch(id)
            {
                case "paragraph.write": WordParagraphWriter.Apply(app,a); break;
                case "text.insert_before": sel.Range.InsertBefore(CapabilityArgs.S(a,"text","")); break;
                case "text.insert_after": sel.Range.InsertAfter(CapabilityArgs.S(a,"text","")); break;
                case "text.find_replace": { string findText=CapabilityArgs.S(a,"find",""); if(findText.Length==0) throw new ArgumentException("find must not be empty."); OMNIX.Core.Security.OfficeWriteSafety.ValidateWordFindReplace(findText,CapabilityArgs.S(a,"replace","")); if(findText.Length>WordReview.MaxFindChars) throw new ArgumentException("find exceeds Word's "+WordReview.MaxFindChars+"-character limit."); var f=doc.Content.Find; f.ClearFormatting(); f.Replacement.ClearFormatting(); f.Text=findText; f.Replacement.Text=CapabilityArgs.S(a,"replace",""); if(CapabilityArgs.S(a,"replace","").Length>WordReview.MaxReplaceChars) throw new ArgumentException("replace exceeds Word's "+WordReview.MaxReplaceChars+"-character Replacement limit."); f.MatchCase=CapabilityArgs.B(a,"matchCase",false); f.MatchWholeWord=CapabilityArgs.B(a,"wholeWord",false); f.MatchWildcards=false; f.MatchSoundsLike=false; f.MatchAllWordForms=false; f.MatchAlefHamza=false; f.MatchDiacritics=false; f.MatchKashida=false; f.IgnoreSpace=false; f.IgnorePunct=false; f.MatchByte=false; f.Forward=true; f.Wrap=Word.WdFindWrap.wdFindStop; f.Execute(Replace:Word.WdReplace.wdReplaceAll); break; }
                case "selection.font": { string n=CapabilityArgs.S(a,"name",""); float? size=CapabilityArgs.Has(a, "size")?(float)CapabilityArgs.D(a,"size",11,6,96):(float?)null; int? bold=CapabilityArgs.Has(a, "bold")?(CapabilityArgs.B(a,"bold")?-1:0):(int?)null; int? italic=CapabilityArgs.Has(a, "italic")?(CapabilityArgs.B(a,"italic")?-1:0):(int?)null; Word.WdUnderline? underline=CapabilityArgs.Has(a, "underline")?(CapabilityArgs.B(a,"underline")?Word.WdUnderline.wdUnderlineSingle:Word.WdUnderline.wdUnderlineNone):(Word.WdUnderline?)null; string color=CapabilityArgs.S(a,"color",""); int? colorOle=color.Length>0?CapabilityArgs.ColorOle(color):(int?)null; var ft=sel.Font; if(n.Length>0){ft.Name=n; ft.NameBi=n;} if(size!=null){ft.Size=size.Value; ft.SizeBi=size.Value;} if(bold!=null){ft.Bold=bold.Value; ft.BoldBi=bold.Value;} if(italic!=null){ft.Italic=italic.Value; ft.ItalicBi=italic.Value;} if(n.Length>0&&(!string.Equals(ft.Name,n,StringComparison.OrdinalIgnoreCase)||!string.Equals(ft.NameBi,n,StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Selection font read-back verification failed (complex-script font included)."); if(underline!=null)ft.Underline=underline.Value; if(colorOle!=null)ft.Color=(Word.WdColor)colorOle.Value; break; }
                case "selection.paragraph": { string al=CapabilityArgs.S(a,"alignment","").Trim().ToLowerInvariant(); Word.WdParagraphAlignment? alignment=al.Length==0?(Word.WdParagraphAlignment?)null:al=="left"?Word.WdParagraphAlignment.wdAlignParagraphLeft:al=="center"?Word.WdParagraphAlignment.wdAlignParagraphCenter:al=="right"?Word.WdParagraphAlignment.wdAlignParagraphRight:al=="justify"?Word.WdParagraphAlignment.wdAlignParagraphJustify:throw new ArgumentException("alignment must be left, center, right or justify."); float? spaceBefore=CapabilityArgs.Has(a, "spaceBefore")?(float)CapabilityArgs.D(a,"spaceBefore",0,0,500):(float?)null; float? spaceAfter=CapabilityArgs.Has(a, "spaceAfter")?(float)CapabilityArgs.D(a,"spaceAfter",0,0,500):(float?)null; float? lineSpacing=CapabilityArgs.Has(a, "lineSpacing")?(float)CapabilityArgs.D(a,"lineSpacing",12,1,500):(float?)null; var p=sel.ParagraphFormat; if(alignment!=null)p.Alignment=alignment.Value; if(spaceBefore!=null)p.SpaceBefore=spaceBefore.Value; if(spaceAfter!=null)p.SpaceAfter=spaceAfter.Value; if(lineSpacing!=null)p.LineSpacing=lineSpacing.Value; break; }
                case "selection.style": sel.set_Style(CapabilityArgs.S(a,"style","Normal")); break;
                case "selection.bullets": if(CapabilityArgs.B(a,"enabled",true))sel.Range.ListFormat.ApplyBulletDefault();else sel.Range.ListFormat.RemoveNumbers(); break;
                case "selection.numbering": if(CapabilityArgs.B(a,"enabled",true))sel.Range.ListFormat.ApplyNumberDefault();else sel.Range.ListFormat.RemoveNumbers(); break;
                case "table.insert": { var t=doc.Tables.Add(sel.Range,CapabilityArgs.I(a,"rows",2,1,200),CapabilityArgs.I(a,"columns",2,1,63)); ApplyWordTableDesign(t); break; }
                case "table.add_row": { var t=table(); if(sel.Rows.Count!=1) throw new InvalidOperationException("Selection is not inside a single table row."); string pos=CapabilityArgs.S(a,"position","after").Trim().ToLowerInvariant(); if(pos!="after"&&pos!="before") throw new ArgumentException("position must be after or before."); Word.Row cur=null; try{cur=sel.Rows.Count>0?sel.Rows[1]:null;}catch{} if(cur==null) cur=t.Rows[1]; if(pos=="before")t.Rows.Add(cur);else if(cur.Index<t.Rows.Count)t.Rows.Add(t.Rows[cur.Index+1]);else t.Rows.Add(); break; }
                case "table.add_column": { var t=table(); if(sel.Columns.Count!=1) throw new InvalidOperationException("Selection is not inside a single table column."); string pos=CapabilityArgs.S(a,"position","after").Trim().ToLowerInvariant(); if(pos!="after"&&pos!="before") throw new ArgumentException("position must be after or before."); Word.Column cur=null; try{cur=sel.Columns.Count>0?sel.Columns[1]:null;}catch{} if(cur==null) cur=t.Columns[1]; if(pos=="before")t.Columns.Add(cur);else if(cur.Index<t.Columns.Count)t.Columns.Add(t.Columns[cur.Index+1]);else t.Columns.Add(); break; }
                case "table.autofit": { string m=CapabilityArgs.S(a,"mode","content").Trim().ToLowerInvariant(); if(m!="content"&&m!="window"&&m!="fixed") throw new ArgumentException("mode must be content, window or fixed."); table().AutoFitBehavior(m=="window"?Word.WdAutoFitBehavior.wdAutoFitWindow:m=="fixed"?Word.WdAutoFitBehavior.wdAutoFitFixed:Word.WdAutoFitBehavior.wdAutoFitContent); break; }
                case "break.page": sel.InsertBreak(Word.WdBreakType.wdPageBreak); break;
                case "break.section": { string t=CapabilityArgs.S(a,"type","nextPage").Trim().ToLowerInvariant(); if(t!="nextpage"&&t!="continuous"&&t!="evenpage"&&t!="oddpage") throw new ArgumentException("type must be nextPage, continuous, evenPage or oddPage."); sel.InsertBreak(t=="continuous"?Word.WdBreakType.wdSectionBreakContinuous:t=="evenpage"?Word.WdBreakType.wdSectionBreakEvenPage:t=="oddpage"?Word.WdBreakType.wdSectionBreakOddPage:Word.WdBreakType.wdSectionBreakNextPage); break; }
                case "header.set": { var section=sel.Sections[1]; var target=section.Headers[Word.WdHeaderFooterIndex.wdHeaderFooterPrimary]; WordReview.CheckHeaderFooterPin(a,section.Index,"primaryheader",WordReviewCom.TrimStoryText(target.Range.Text??""),target.LinkToPrevious,section.PageSetup.OddAndEvenPagesHeaderFooter!=0,section.PageSetup.DifferentFirstPageHeaderFooter!=0); target.Range.Text=WordReview.AppliedHeaderFooterText(id,CapabilityArgs.RequiredText(a)); break; }
                case "footer.set": { var section=sel.Sections[1]; var target=section.Footers[Word.WdHeaderFooterIndex.wdHeaderFooterPrimary]; WordReview.CheckHeaderFooterPin(a,section.Index,"primaryfooter",WordReviewCom.TrimStoryText(target.Range.Text??""),target.LinkToPrevious,section.PageSetup.OddAndEvenPagesHeaderFooter!=0,section.PageSetup.DifferentFirstPageHeaderFooter!=0); target.Range.Text=WordReview.AppliedHeaderFooterText(id,CapabilityArgs.RequiredText(a)); break; }
                case "bookmark.add": { string n=OMNIX.Core.Tools.WordLane.ValidateBookmarkName(CapabilityArgs.S(a,"name","")); Word.Range oldRange=null; if(doc.Bookmarks.Exists(n)) { oldRange=doc.Bookmarks[n].Range.Duplicate; doc.Bookmarks[n].Delete(); } try { doc.Bookmarks.Add(n,sel.Range); } catch { if(oldRange!=null && !doc.Bookmarks.Exists(n)) try{doc.Bookmarks.Add(n,oldRange);}catch{} throw; } if(!doc.Bookmarks.Exists(n))throw new InvalidOperationException("bookmark.add read-back verification failed."); break; }
                case "bookmark.delete": { string n=OMNIX.Core.Tools.WordLane.ValidateBookmarkName(CapabilityArgs.S(a,"name","")); if(!doc.Bookmarks.Exists(n))throw new ArgumentException("Bookmark '"+n+"' does not exist."); doc.Bookmarks[n].Delete(); if(doc.Bookmarks.Exists(n))throw new InvalidOperationException("bookmark.delete read-back verification failed."); break; }
                case "comment.add": { string text=CapabilityArgs.S(a,"text",""); if(text.Length>10000) throw new ArgumentException("comment text must be at most 10000 characters."); var added=doc.Comments.Add(sel.Range,text); if(added==null) throw new InvalidOperationException("Comment add read-back verification failed."); break; }
                case "hyperlink.add": doc.Hyperlinks.Add(sel.Range,OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(CapabilityArgs.S(a,"url","")),Type.Missing,Type.Missing,CapabilityArgs.S(a,"text",sel.Text)); break;
                case "review.track_changes": doc.TrackRevisions=CapabilityArgs.B(a,"enabled",true); break;
                case "review.accept_all": WordReview.CheckExpectedCount(a,doc.Revisions.Count); doc.AcceptAllRevisions(); break;
                case "review.reject_all": WordReview.CheckExpectedCount(a,doc.Revisions.Count); doc.RejectAllRevisions(); break;
                case "review.accept_one": WordReviewCom.DecideRevision(doc,CapabilityArgs.I(a,"index",0,1,100000),CapabilityArgs.S(a,"key",""),true); break;
                case "review.reject_one": WordReviewCom.DecideRevision(doc,CapabilityArgs.I(a,"index",0,1,100000),CapabilityArgs.S(a,"key",""),false); break;
                case "page.orientation": { ExcelCapabilityPlan.ValidateHostPageArgs("word",id,a); string o=CapabilityArgs.S(a,"orientation","portrait").Trim().ToLowerInvariant(); if(o!="portrait"&&o!="landscape") throw new ArgumentException("orientation must be portrait or landscape."); var setup=sel.Sections[1].PageSetup; var expected=o=="landscape"?Word.WdOrientation.wdOrientLandscape:Word.WdOrientation.wdOrientPortrait; PageSetupGuard.Execute("execute_office_capability","page_setup","section1","unknown",id,true,new[]{new PageSetupSpec("Orientation",PageSetupValue.Enum,expected,()=>setup.Orientation,v=>setup.Orientation=(Word.WdOrientation)v)}); break; }
                case "page.margins": { var keys=ExcelCapabilityPlan.ValidateHostPageArgs("word",id,a); var p=sel.Sections[1].PageSetup; var specs=new System.Collections.Generic.List<PageSetupSpec>(); if(keys.Contains("top")) specs.Add(new PageSetupSpec("TopMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"top",72,0,1000),()=>p.TopMargin,v=>p.TopMargin=Convert.ToSingle(v))); if(keys.Contains("bottom")) specs.Add(new PageSetupSpec("BottomMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"bottom",72,0,1000),()=>p.BottomMargin,v=>p.BottomMargin=Convert.ToSingle(v))); if(keys.Contains("left")) specs.Add(new PageSetupSpec("LeftMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"left",72,0,1000),()=>p.LeftMargin,v=>p.LeftMargin=Convert.ToSingle(v))); if(keys.Contains("right")) specs.Add(new PageSetupSpec("RightMargin",PageSetupValue.Double,(float)CapabilityArgs.D(a,"right",72,0,1000),()=>p.RightMargin,v=>p.RightMargin=Convert.ToSingle(v))); PageSetupGuard.Execute("execute_office_capability","page_setup","section1","unknown",id,true,specs); break; }
                case "page.columns": { ExcelCapabilityPlan.ValidateHostPageArgs("word",id,a); var p=sel.Sections[1].PageSetup; int count=CapabilityArgs.I(a,"count",1,1,12); PageSetupGuard.Execute("execute_office_capability","page_setup","section1","unknown",id,true,new[]{new PageSetupSpec("TextColumns.Count",PageSetupValue.Int,count,()=>p.TextColumns.Count,v=>p.TextColumns.SetCount(Convert.ToInt32(v)))}); break; }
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
            ExcelCapabilityPlan.ValidateHostArgs("powerpoint",id,CapabilityArgs.Args(root));
            var p=CapabilityArgs.ActivePresentation(app); if(p==null) throw new InvalidOperationException("No active presentation.");
            // Slide index bounds at preview, not after confirmation:
            // slide.add index 999 / slide.move index 999 previewed
            // clean and threw at apply.
            var previewArgs=CapabilityArgs.Args(root);
            if(id=="slide.add"&&previewArgs["index"]!=null)
                CapabilityArgs.I(previewArgs,"index",p.Slides.Count+1,1,p.Slides.Count+1);
            if(id=="slide.move"&&previewArgs["index"]!=null)
                CapabilityArgs.I(previewArgs,"index",1,1,p.Slides.Count);
            // Live-target overload: the presentation is in hand, so a
            // missing/ambiguous/wrong-type slide/shape/section/layout
            // is refused BEFORE the user confirms, not at apply.
            string detail=CapabilityArgs.SafetyPreviewDetail(id,CapabilityArgs.Args(root)) ?? OfficeCapabilityMedia.DescribePreview(HostType.PowerPoint,id,CapabilityArgs.Args(root)) ?? OfficeCapabilityPowerPoint.DescribePreview(p,id,CapabilityArgs.Args(root));
            OfficeCapabilityPowerPoint.ValidatePreviewTarget(p,id,CapabilityArgs.Args(root));
            string pptAfter = detail ?? CapabilityArgs.PreviewDetail(id, CapabilityArgs.Args(root));
            // Target existence/type/ambiguity is proven BEFORE
            // confirmation, and the preview names the exact target
            // (slide title, shape name/type, section name) instead
            // of a bare index the user cannot verify.
            string targetIdentity = ValidatePowerPointTarget(p, id, CapabilityArgs.Args(root));
            if (targetIdentity != null)
                pptAfter = pptAfter + "\nTarget: " + targetIdentity;
            return new WritePreview{ToolName=ToolNames.ExecuteOfficeCapability,Title="PowerPoint capability — "+id,
                TitleFa=CapabilityPreviewText.TitleFa("PowerPoint", id),
                SummaryEn="Run PowerPoint capability " + id, SummaryFa=CapabilityPreviewText.SummaryFa("PowerPoint", id),
                DetailsEn=CapabilityPreviewText.DetailsEn("Presentation: "+p.Name+"; slides="+p.Slides.Count, pptAfter),
                DetailsFa=CapabilityPreviewText.DetailsFa("ارائه: "+p.Name+"؛ اسلایدها="+Localization.BidiText.LocalizeDigits(p.Slides.Count.ToString(), true), pptAfter),
                Before="Presentation: "+p.Name+"; slides="+p.Slides.Count,After=pptAfter,ArgumentsJson=json};
        }
        private static string ValidatePowerPointTarget(Ppt.Presentation p, string id, JObject a)
        {
            if (id == "section.rename" || id == "section.delete")
            {
                var sections = p.SectionProperties;
                int section = CapabilityArgs.I(a, "section", 1, 1, Math.Max(1, sections.Count));
                if (sections.Count == 0)
                    throw new InvalidOperationException("This presentation has no sections.");
                string name = sections.Name(section);
                int firstSlide = 0;
                try { firstSlide = sections.FirstSlide(section); } catch { }
                return "section " + section + " of " + sections.Count +
                       " ('" + name + "'" +
                       (firstSlide > 0 ? ", starting at slide " + firstSlide : "") + ")";
            }
            bool needsSlide = CapabilityArgs.Has(a, "slide") ||
                id.StartsWith("shape.") || id.StartsWith("table.") ||
                id.StartsWith("chart.") || id.StartsWith("text.") ||
                id.StartsWith("notes.") || id.StartsWith("slide.") ||
                id.StartsWith("picture.") || id.StartsWith("animation.") ||
                id == "hyperlink.add";
            if (!needsSlide || id == "slide.add" ||
                id == "transition.apply_all")
                return null;
            int slideIndex = CapabilityArgs.I(a, "slide", 1, 1, Math.Max(1, p.Slides.Count));
            if (p.Slides.Count == 0)
                throw new InvalidOperationException("This presentation has no slides.");
            var slide = p.Slides[slideIndex];
            string identity = "slide " + slideIndex + " of " + p.Slides.Count;
            try
            {
                if (slide.Shapes.HasTitle == Office.MsoTriState.msoTrue &&
                    slide.Shapes.Title != null &&
                    slide.Shapes.Title.HasTextFrame == Office.MsoTriState.msoTrue)
                {
                    string title = (slide.Shapes.Title.TextFrame.TextRange.Text ?? "").Trim();
                    if (title.Length > 0)
                        identity += " ('" + (title.Length > 80 ? title.Substring(0, 80) + "…" : title) + "')";
                }
            }
            catch { }
            if (CapabilityArgs.Has(a, "shape"))
            {
                string raw = CapabilityArgs.S(a, "shape", "").Trim();
                if (raw.Length > 0)
                {
                    var shape = OfficeCapabilityPowerPoint.ResolveShapeChecked(slide, raw);
                    if (id.StartsWith("table.") &&
                        shape.HasTable != Office.MsoTriState.msoTrue)
                        throw new InvalidOperationException("Shape '" + shape.Name + "' on slide " + slideIndex + " is not a table.");
                    if (id.StartsWith("chart.") &&
                        shape.HasChart != Office.MsoTriState.msoTrue)
                        throw new InvalidOperationException("Shape '" + shape.Name + "' on slide " + slideIndex + " is not a chart.");
                    if (id == "picture.crop" &&
                        shape.Type != Office.MsoShapeType.msoPicture &&
                        shape.Type != Office.MsoShapeType.msoLinkedPicture)
                        throw new InvalidOperationException("Shape '" + shape.Name + "' on slide " + slideIndex + " is not a picture.");
                    if (id == "shape.ungroup" &&
                        shape.Type != Office.MsoShapeType.msoGroup)
                        throw new InvalidOperationException("Shape '" + shape.Name + "' on slide " + slideIndex + " is not a group.");
                    if ((id.StartsWith("text.") || id == "shape.text") &&
                        shape.HasTextFrame != Office.MsoTriState.msoTrue)
                        throw new InvalidOperationException("Shape '" + shape.Name + "' on slide " + slideIndex + " has no text frame.");
                    identity += ", shape '" + shape.Name + "' (" + shape.Type + ")";
                }
            }
            if (id.StartsWith("notes."))
            {
                var notes = CapabilityArgs.NotesBodyShape(slide);
                if (notes == null || notes.TextFrame == null)
                    throw new InvalidOperationException("Speaker-notes placeholder is unavailable on slide " + slideIndex + ".");
            }
            return identity;
        }
        public static void Apply(Ppt.Application app,string json)
        {
            var root=CapabilityArgs.Obj(json); string id=CapabilityArgs.Capability(root); var a=CapabilityArgs.Args(root);
            if(!OfficeCapabilityRegistry.Exists(HostType.PowerPoint,id)) throw new ArgumentException("Unsupported PowerPoint capability: "+id);
            ExcelCapabilityPlan.ValidateHostArgs("powerpoint",id,a);
            var p=CapabilityArgs.ActivePresentation(app); if(p==null) throw new InvalidOperationException("No active presentation.");
            Func<Ppt.Slide> slide=()=>p.Slides[CapabilityArgs.I(a,"slide",1,1,p.Slides.Count)];
            Func<Ppt.Shape> shape=()=>OfficeCapabilityPowerPoint.ResolveShapeChecked(slide(),CapabilityArgs.S(a,"shape",""));
            switch(id)
            {
                case "slide.add": { int ix=CapabilityArgs.I(a,"index",p.Slides.Count+1,1,p.Slides.Count+1); string l=CapabilityArgs.S(a,"layout","blank").Trim().ToLowerInvariant(); if(l!="blank"&&l!="title"&&l!="text") throw new ArgumentException("layout must be blank, title or text."); var layout=l=="title"?Ppt.PpSlideLayout.ppLayoutTitle:l=="text"?Ppt.PpSlideLayout.ppLayoutText:Ppt.PpSlideLayout.ppLayoutBlank; PowerPointMasterCom.AddSlide(p,ix,l!="blank",l=="text",layout); try{ if(app.ActiveWindow!=null) app.ActiveWindow.View.GotoSlide(ix); }catch{} break; }
                case "slide.delete": { if(!CapabilityArgs.Has(a,"slide")) throw new ArgumentException("slide.delete needs an explicit slide index; refusing to delete slide 1 by default. This cannot be journal-reverted."); slide().Delete(); break; }
                case "slide.duplicate": { if(!CapabilityArgs.Has(a,"slide")) throw new ArgumentException("slide.duplicate needs an explicit slide."); slide().Duplicate(); break; }
                case "slide.move": { if(!CapabilityArgs.Has(a,"slide")||!CapabilityArgs.Has(a,"index")) throw new ArgumentException("slide.move needs explicit slide and index."); slide().MoveTo(CapabilityArgs.I(a,"index",1,1,p.Slides.Count)); break; }
                case "slide.background": { var s=slide(); int rgb=CapabilityArgs.ColorOle(CapabilityArgs.S(a,"color","")); var oldFollow=s.FollowMasterBackground; int oldRgb=0; bool hadRgb=false; try{ oldRgb=s.Background.Fill.ForeColor.RGB; hadRgb=true; }catch{} try{ s.FollowMasterBackground=Office.MsoTriState.msoFalse; s.Background.Fill.ForeColor.RGB=rgb; s.Background.Fill.Solid(); if(s.Background.Fill.ForeColor.RGB!=rgb) throw new InvalidOperationException("Slide background read-back verification failed; previous background restored."); }catch{ try{ s.FollowMasterBackground=oldFollow; if(hadRgb){ s.Background.Fill.ForeColor.RGB=oldRgb; s.Background.Fill.Solid(); } }catch{} throw; } break; }
                case "shape.textbox": { var sl=slide(); float left=(float)CapabilityArgs.D(a,"left",50,0,5000),top=(float)CapabilityArgs.D(a,"top",50,0,5000),width=(float)CapabilityArgs.D(a,"width",300,1,5000),height=(float)CapabilityArgs.D(a,"height",100,1,5000); string text=CapabilityArgs.S(a,"text",""); var sh=sl.Shapes.AddTextbox(Office.MsoTextOrientation.msoTextOrientationHorizontal,left,top,width,height); try{ sh.TextFrame.TextRange.Text=text; PowerPointMasterCom.ApplyTextDesign(sl,sh,text,false); if(!PowerPointFidelity.SameText(sh.TextFrame.TextRange.Text,text)) throw new InvalidOperationException("Textbox text read-back verification failed."); }catch{ try{sh.Delete();}catch{} throw; } try{sh.Select();}catch{} break; }
                case "shape.add": { string t=PowerPointFidelity.ValidateAutoShapeType(CapabilityArgs.S(a,"type","rectangle")); float left=(float)CapabilityArgs.D(a,"left",50,0,5000),top=(float)CapabilityArgs.D(a,"top",50,0,5000),width=(float)CapabilityArgs.D(a,"width",200,1,5000),height=(float)CapabilityArgs.D(a,"height",100,1,5000); Ppt.Shape sh; if(t=="line") sh=slide().Shapes.AddLine(left,top,left+width,top+height); else sh=slide().Shapes.AddShape(OfficeCapabilityPowerPoint.MapAutoShape(t),left,top,width,height); try{sh.Select();}catch{} break; }
                case "shape.delete": shape().Delete(); break;
                case "shape.text": { var sh=shape(); if(sh.HasTextFrame!=Office.MsoTriState.msoTrue) throw new InvalidOperationException("Shape has no text frame; font formatting cannot apply."); string text=CapabilityArgs.RequiredText(a); string oldText=sh.TextFrame.TextRange.Text??""; try{ sh.TextFrame.TextRange.Text=text; PowerPointMasterCom.ApplyScriptTextDesign(sh, text); if(!string.Equals(Agent.OfficePostconditions.NormalizeLineEndings(sh.TextFrame.TextRange.Text),Agent.OfficePostconditions.NormalizeLineEndings(text),StringComparison.Ordinal)) throw new InvalidOperationException("Shape text read-back verification failed; previous text restored."); }catch{ try{sh.TextFrame.TextRange.Text=oldText;}catch{} throw; } break; }
                case "shape.position": { PowerPointFidelity.ValidateShapePositionArgs(a); var sh=shape(); double? left=CapabilityArgs.Has(a,"left")?(double?)CapabilityArgs.D(a,"left",sh.Left,-5000,10000):null; double? top=CapabilityArgs.Has(a,"top")?(double?)CapabilityArgs.D(a,"top",sh.Top,-5000,10000):null; double? width=CapabilityArgs.Has(a,"width")?(double?)CapabilityArgs.D(a,"width",sh.Width,1,10000):null; double? height=CapabilityArgs.Has(a,"height")?(double?)CapabilityArgs.D(a,"height",sh.Height,1,10000):null; float oldL=sh.Left,oldT=sh.Top,oldW=sh.Width,oldH=sh.Height; try{ if(left.HasValue)sh.Left=(float)left.Value; if(top.HasValue)sh.Top=(float)top.Value; if(width.HasValue)sh.Width=(float)width.Value; if(height.HasValue)sh.Height=(float)height.Value; if((left.HasValue&&Math.Abs(sh.Left-left.Value)>0.5)||(top.HasValue&&Math.Abs(sh.Top-top.Value)>0.5)||(width.HasValue&&Math.Abs(sh.Width-width.Value)>0.5)||(height.HasValue&&Math.Abs(sh.Height-height.Value)>0.5)) throw new InvalidOperationException("shape.position read-back verification failed; previous geometry restored."); }catch{ try{sh.Left=oldL;sh.Top=oldT;sh.Width=oldW;sh.Height=oldH;}catch{} throw; } break; }
                case "shape.format": { var sh=shape(); string fc=CapabilityArgs.S(a,"fillColor",""),lc=CapabilityArgs.S(a,"lineColor",""),tc=CapabilityArgs.S(a,"fontColor",""); int? fillRgb=fc.Length>0?(int?)CapabilityArgs.ColorOle(fc):null; int? lineRgb=lc.Length>0?(int?)CapabilityArgs.ColorOle(lc):null; int? fontRgb=tc.Length>0?(int?)CapabilityArgs.ColorOle(tc):null; float? fontSize=CapabilityArgs.Has(a,"fontSize")?(float?)Agent.Database.DesignSystem.Ppt.ClampFontSize(CapabilityArgs.D(a,"fontSize",18,6,96)):null; bool? bold=CapabilityArgs.Has(a,"bold")?(bool?)CapabilityArgs.B(a,"bold"):null; if(fillRgb==null&&lineRgb==null&&fontRgb==null&&fontSize==null&&bold==null) throw new ArgumentException("set at least one of fillColor, lineColor, fontColor, fontSize, bold."); bool hasText=sh.HasTextFrame==Office.MsoTriState.msoTrue; if((fontRgb.HasValue||fontSize.HasValue||bold.HasValue)&&!hasText) throw new InvalidOperationException("Shape has no text frame."); int oldFill=0,oldLine=0,oldFont=0; float oldSize=0; var oldBold=Office.MsoTriState.msoFalse; try{ if(fillRgb.HasValue)oldFill=sh.Fill.ForeColor.RGB; if(lineRgb.HasValue)oldLine=sh.Line.ForeColor.RGB; if(hasText){ var f0=sh.TextFrame.TextRange.Font; if(fontRgb.HasValue)oldFont=f0.Color.RGB; if(fontSize.HasValue)oldSize=f0.Size; if(bold.HasValue)oldBold=f0.Bold; } }catch{} try{ if(fillRgb.HasValue){sh.Fill.ForeColor.RGB=fillRgb.Value;sh.Fill.Solid();} if(lineRgb.HasValue){sh.Line.Visible=Office.MsoTriState.msoTrue;sh.Line.ForeColor.RGB=lineRgb.Value;} if(hasText){ var ft=sh.TextFrame.TextRange.Font; if(fontRgb.HasValue)ft.Color.RGB=fontRgb.Value; if(fontSize.HasValue)ft.Size=fontSize.Value; if(bold.HasValue)ft.Bold=bold.Value?Office.MsoTriState.msoTrue:Office.MsoTriState.msoFalse; } if(fillRgb.HasValue&&(sh.Fill.Type!=Office.MsoFillType.msoFillSolid||sh.Fill.ForeColor.RGB!=fillRgb.Value)) throw new InvalidOperationException("shape.format fill read-back verification failed."); if(lineRgb.HasValue&&(sh.Line.Visible!=Office.MsoTriState.msoTrue||sh.Line.ForeColor.RGB!=lineRgb.Value)) throw new InvalidOperationException("shape.format line read-back verification failed."); if(hasText){ var fv=sh.TextFrame.TextRange.Font; if((fontRgb.HasValue&&fv.Color.RGB!=fontRgb.Value)||(fontSize.HasValue&&Math.Abs(fv.Size-fontSize.Value)>0.5)||(bold.HasValue&&fv.Bold!=(bold.Value?Office.MsoTriState.msoTrue:Office.MsoTriState.msoFalse))) throw new InvalidOperationException("shape.format font read-back verification failed."); } }catch{ try{ if(fillRgb.HasValue){sh.Fill.ForeColor.RGB=oldFill;sh.Fill.Solid();} if(lineRgb.HasValue)sh.Line.ForeColor.RGB=oldLine; if(hasText){ var ft=sh.TextFrame.TextRange.Font; if(fontRgb.HasValue)ft.Color.RGB=oldFont; if(fontSize.HasValue)ft.Size=oldSize; if(bold.HasValue)ft.Bold=oldBold; } }catch{} throw; } break; }
                case "shape.zorder": { var sh=shape(); string pos=CapabilityArgs.S(a,"position","front").Trim().ToLowerInvariant(); if(pos!="front"&&pos!="back"&&pos!="forward"&&pos!="backward") throw new ArgumentException("position must be front, back, forward or backward."); sh.ZOrder(pos=="back"?Office.MsoZOrderCmd.msoSendToBack:pos=="forward"?Office.MsoZOrderCmd.msoBringForward:pos=="backward"?Office.MsoZOrderCmd.msoSendBackward:Office.MsoZOrderCmd.msoBringToFront);break; }
                case "shape.align": { var sh=shape(); string al=CapabilityArgs.S(a,"alignment","left").Trim().ToLowerInvariant(); if(al!="left"&&al!="center"&&al!="right"&&al!="top"&&al!="middle"&&al!="bottom") throw new ArgumentException("alignment must be left, center, right, top, middle or bottom."); try{ if(app.ActiveWindow!=null) app.ActiveWindow.View.GotoSlide(slide().SlideIndex); }catch{} sh.Select(); var range=app.ActiveWindow.Selection.ShapeRange; range.Align(al=="center"?Office.MsoAlignCmd.msoAlignCenters:al=="right"?Office.MsoAlignCmd.msoAlignRights:al=="top"?Office.MsoAlignCmd.msoAlignTops:al=="middle"?Office.MsoAlignCmd.msoAlignMiddles:al=="bottom"?Office.MsoAlignCmd.msoAlignBottoms:Office.MsoAlignCmd.msoAlignLefts,Office.MsoTriState.msoTrue);break; }
                case "table.add": { var sl=slide(); int rows=CapabilityArgs.I(a,"rows",2,1,75),cols=CapabilityArgs.I(a,"columns",2,1,75); float left=(float)CapabilityArgs.D(a,"left",50,0,5000),top=(float)CapabilityArgs.D(a,"top",50,0,5000),width=(float)CapabilityArgs.D(a,"width",500,1,5000),height=(float)CapabilityArgs.D(a,"height",200,1,5000); var sh=sl.Shapes.AddTable(rows,cols,left,top,width,height); try{ PowerPointMasterCom.ApplyTableDesign(sl,sh); }catch{ try{sh.Delete();}catch{} throw; } try{sh.Select();}catch{} break; }
                case "table.cell_text": { var sh=shape(); if(sh.HasTable!=Office.MsoTriState.msoTrue)throw new InvalidOperationException("Shape is not a table."); int row=CapabilityArgs.I(a,"row",1,1,sh.Table.Rows.Count),col=CapabilityArgs.I(a,"column",1,1,sh.Table.Columns.Count); string text=CapabilityArgs.RequiredText(a); var cellRange=sh.Table.Cell(row,col).Shape.TextFrame.TextRange; string oldText=cellRange.Text??""; try{ cellRange.Text=text; PowerPointMasterCom.ApplyCellTextDesign(sh.Table.Cell(row,col).Shape, Agent.Database.DesignSystem.IsPersianText(text)); if(!string.Equals(Agent.OfficePostconditions.NormalizeLineEndings(cellRange.Text),Agent.OfficePostconditions.NormalizeLineEndings(text),StringComparison.Ordinal)) throw new InvalidOperationException("Table cell text read-back verification failed; previous text restored."); }catch{ try{cellRange.Text=oldText;}catch{} throw; } break; }
                case "notes.set": { var sh=CapabilityArgs.NotesBodyShape(slide()); if(sh==null||sh.TextFrame==null) throw new InvalidOperationException("Speaker-notes placeholder is unavailable on this slide."); string text=CapabilityArgs.RequiredText(a); string oldText=sh.TextFrame.TextRange.Text??""; try{ sh.TextFrame.TextRange.Text=text; PowerPointMasterCom.ApplyScriptTextDesign(sh, text); if(!PowerPointFidelity.SameText(sh.TextFrame.TextRange.Text,text)) throw new InvalidOperationException("Speaker-notes read-back verification failed; previous notes restored."); }catch{ try{sh.TextFrame.TextRange.Text=oldText;}catch{} throw; } break; }
                case "hyperlink.add": { var sh=shape(); string url=OMNIX.Core.Security.OfficeWriteSafety.ValidateHyperlinkUrl(CapabilityArgs.S(a,"url","")); var settings=sh.ActionSettings[Ppt.PpMouseActivation.ppMouseClick]; var oldAction=settings.Action; string oldAddress=""; try{ oldAddress=settings.Hyperlink.Address??""; }catch{} try{ settings.Action=Ppt.PpActionType.ppActionHyperlink; settings.Hyperlink.Address=url; if(!string.Equals(settings.Hyperlink.Address,url,StringComparison.Ordinal)) throw new InvalidOperationException("Hyperlink read-back verification failed; previous action restored."); }catch{ try{ settings.Action=oldAction; if(oldAction==Ppt.PpActionType.ppActionHyperlink) settings.Hyperlink.Address=oldAddress; }catch{} throw; } break; }
                case "animation.fade": { var s=slide(); var sh=shape(); OfficeCapabilityPowerPoint.RequireNoDuplicateAnimation(s,sh,Ppt.MsoAnimEffect.msoAnimEffectFade); s.TimeLine.MainSequence.AddEffect(sh,Ppt.MsoAnimEffect.msoAnimEffectFade,Ppt.MsoAnimateByLevel.msoAnimateLevelNone,Ppt.MsoAnimTriggerType.msoAnimTriggerAfterPrevious); break; }
                case "transition.fade": slide().SlideShowTransition.EntryEffect=Ppt.PpEntryEffect.ppEffectFadeSmoothly; break;
                default: if (OfficeCapabilityExtensions.TryApplyPowerPoint(app,id,a)) break; throw new ArgumentException("Unsupported PowerPoint capability: "+id);
            }
        }

    }
}
