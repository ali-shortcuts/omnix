using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
#if !OMNIX_PURE_TEST
using Word = Microsoft.Office.Interop.Word;
#endif

namespace OMNIX.Core.Tools
{
    // A bounded native paragraph operation, independent of the user's caret/selection.
    public static class WordParagraphWriter
    {
        public static int StyleId(string role)
        {
            role=(role??"").Trim().ToLowerInvariant();
            // WdBuiltinStyle values (wdStyleTitle/Heading1/BodyText),
            // literals so pure validation compiles without COM.
            if(role=="title") return -63;
            if(role=="heading") return -2;
            if(role=="body") return -67;
            throw new ArgumentException("role must be title, heading or body.");
        }
        // Same spoofing set WordLane.CleanField refuses (bidi
        // overrides/isolates, LRM/RLM, ALM, BOM) plus unpaired
        // surrogates: paragraph.write must not be the one Word write
        // path that plants invisible direction controls.
        private static bool HasSpoofingOrBrokenText(string text)
        {
            for(int i=0;i<text.Length;i++)
            {
                char c=text[i];
                if((c>='\u202A' && c<='\u202E') ||
                   (c>='\u2066' && c<='\u2069') ||
                   c=='\u200E' || c=='\u200F' || c=='\uFEFF' ||
                   c=='\u061C') return true;
                if(char.IsHighSurrogate(c) &&
                   (i+1>=text.Length || !char.IsLowSurrogate(text[i+1])))
                    return true;
                if(char.IsLowSurrogate(c) &&
                   (i==0 || !char.IsHighSurrogate(text[i-1]))) return true;
            }
            return false;
        }
        // Persian digits / integral floats accepted, like every
        // other Word capability (models emit Persian digits and 2.0).
        public static int ParagraphIndex(JObject a)
        {
            var token=a==null?null:a["paragraph"];
            double value;
            if(token==null || token.Type==JTokenType.Null ||
                !double.TryParse(OMNIX.Core.Context.HostGuards
                    .NormalizeNumericText(token.ToString().Trim()),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out value) || value!=Math.Floor(value) ||
                value<1 || value>10000)
                throw new ArgumentException("An exact paragraph index between 1 and 10000 is required.");
            return (int)value;
        }
        public static void Validate(JObject a)
        {
            ParagraphIndex(a);
            if(a["text"]==null || a["text"].Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)a["text"]) ||
                ((string)a["text"]).Length>4000 || ((string)a["text"]).Any(c => char.IsControl(c) && c != '\t') ||
                HasSpoofingOrBrokenText((string)a["text"]))
                throw new ArgumentException("text must be one nonempty paragraph of at most 4000 characters without control characters.");
            if(a["expectedBefore"]==null || a["expectedBefore"].Type!=JTokenType.String || ((string)a["expectedBefore"]).Length>4000)
                throw new ArgumentException("expectedBefore must contain the exact inspected paragraph text (empty for a new paragraph).");
            StyleId(a["role"]!=null&&a["role"].Type==JTokenType.String?(string)a["role"]:null);
            foreach(string name in new[]{"rtl","requireBlankDocument"})
                if(a[name]!=null && a[name].Type!=JTokenType.Null && a[name].Type!=JTokenType.Boolean) throw new ArgumentException(name+" must be boolean.");
        }
#if !OMNIX_PURE_TEST
        public static void Prepare(Word.Document doc,JObject a)
        {
            Validate(a);
            if(doc==null || doc.ReadOnly || doc.ProtectionType!=Word.WdProtectionType.wdNoProtection)
                throw new InvalidOperationException("The active Word document is unavailable, read-only or protected.");
            if((bool?)a["requireBlankDocument"]==true &&
                (doc.Content.End-doc.Content.Start>1 || doc.Content.Text!="\r" || doc.Tables.Count!=0 || doc.Shapes.Count!=0 || doc.InlineShapes.Count!=0))
                throw new InvalidOperationException("This template requires an empty main document. Existing content was retained; inspect and edit it instead.");
            int index=ParagraphIndex(a), count=doc.Paragraphs.Count;
            if(index>count+1) throw new ArgumentException("Paragraph gaps are not allowed; inspect the document before appending.");
            if(index==count+1)
            {
                if((string)a["expectedBefore"]!="") throw new ArgumentException("A new paragraph requires empty expectedBefore.");
                if(doc.Paragraphs[count].Range.Tables.Count>0)
                    throw new InvalidOperationException("The document ends inside a table; establish a separate body paragraph before appending.");
                return;
            }
            var range=doc.Paragraphs[index].Range;
            if(range.Tables.Count>0 || range.End-range.Start>4002)
                throw new InvalidOperationException("Target must be a bounded paragraph outside a table.");
            string actual=OfficePostconditions.WordText(range.Text);
            if(!OfficePostconditions.TextMatches(actual,(string)a["expectedBefore"],true) &&
                !OfficePostconditions.TextMatches(actual,(string)a["text"],true))
                throw new InvalidOperationException("The target paragraph changed after inspection. No replacement was applied.");
        }
        public static void Apply(Word.Application app,JObject a)
        {
            var doc=app.ActiveDocument; Prepare(doc,a);
            int index=ParagraphIndex(a); string text=(string)a["text"], role=((string)a["role"]).Trim().ToLowerInvariant();
            Word.UndoRecord undo=null;
            try
            {
                undo=app.UndoRecord; if(undo!=null) undo.StartCustomRecord("OMNIX paragraph.write");
                if(index==doc.Paragraphs.Count+1) doc.Range(doc.Content.End-1,doc.Content.End-1).InsertAfter("\r");
                var paragraph=doc.Paragraphs[index]; var range=paragraph.Range.Duplicate;
                range.End=range.End-1; range.Text=text;
                paragraph=doc.Paragraphs[index]; range=paragraph.Range;
                range.set_Style((object)StyleId(role));
                bool rtl=(bool?)a["rtl"]??true;
                // Deterministic design system (DesignSystem.Word): type
                // scale, theme colours, font, alignment, line spacing.
                var plan=Agent.Database.DesignSystem.Word.PlanFor(role,rtl);
                range.Font.Size=plan.FontSize;
                range.Font.SizeBi=plan.FontSize;
                range.Font.Bold=plan.Bold?-1:0;
                range.Font.BoldBi=plan.Bold?-1:0;
                range.Font.Name=plan.FontName;
                range.Font.NameBi=plan.FontName;
                range.Font.Color=(Word.WdColor)Agent.Database.DesignSystem.OleColor(plan.FontColor);
                paragraph.Format.ReadingOrder=rtl?Word.WdReadingOrder.wdReadingOrderRtl:Word.WdReadingOrder.wdReadingOrderLtr;
                paragraph.Format.Alignment=plan.Alignment=="center"?Word.WdParagraphAlignment.wdAlignParagraphCenter:
                    plan.Alignment=="right"?Word.WdParagraphAlignment.wdAlignParagraphRight:Word.WdParagraphAlignment.wdAlignParagraphLeft;
                paragraph.Format.SpaceAfter=(float)plan.SpaceAfterPt;
                paragraph.Format.LineSpacingRule=Word.WdLineSpacing.wdLineSpaceMultiple;
                paragraph.Format.LineSpacing=(float)(12*plan.LineSpacing);
                // Read back: a style/format COM call can silently
                // retarget or truncate; never claim the paragraph
                // landed without seeing its exact text in place.
                // (Throwing here is a partial apply — the executor
                // journals it with the guarded before-snapshot.)
                string landed=OfficePostconditions.WordText(doc.Paragraphs[index].Range.Text);
                if(!OfficePostconditions.TextMatches(landed,text,true))
                    throw new InvalidOperationException("Paragraph read-back verification failed at paragraph "+index+"; inspect the document before retrying.");
                range.Select();
            }
            finally { if(undo!=null) { try {undo.EndCustomRecord();} catch {} } }
        }
#endif
    }
}
