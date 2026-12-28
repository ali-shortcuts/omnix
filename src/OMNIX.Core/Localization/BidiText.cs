using System;
using System.Text;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Localization
{
    /// <summary>
    /// Bidi isolation for mixed content: English model/provider names, numbers,
    /// codes, formulas and paths embedded in Persian text (and Persian words in
    /// English text) are wrapped in Unicode directional isolates so sentences
    /// never scramble. Pure logic, unit-tested.
    /// </summary>
    public static class BidiText
    {
        private const string Lri = "\u2066"; // LEFT-TO-RIGHT ISOLATE
        private const string Rli = "\u2067"; // RIGHT-TO-LEFT ISOLATE
        private const string Fsi = "\u2068"; // FIRST STRONG ISOLATE
        private const string Pdi = "\u2069"; // POP DIRECTIONAL ISOLATE

        // Latin/digit runs incl. inner separators: "GPT-4o", "16.0.17928",
        // "C:\Users\a", "SUM(A1:A5)", "a@b.com", "https://x.y/?a=b&c=d",
        // "1,000,000", "don't", "50%". A separator only joins the run when
        // more alphanumerics follow it, so trailing sentence punctuation
        // ("word.", "users'") stays outside the isolate — and a grouped
        // number is ONE isolate, never "1" + "," + "000" fragments that
        // reorder around the neutral comma in RTL text.
        // A multi-word English phrase is ONE run: isolating each word
        // separately lays the isolates out right-to-left in an RTL
        // paragraph, so "Waiting for model" would read "model for
        // Waiting". Words join across single spaces/tabs only (never a
        // newline), and non-ASCII Latin letters (café, naïve) stay in
        // the run instead of splitting it. Formula/sheet operators
        // (<> ; ! ^ | [ ] { }) are separators inside a run too:
        // without them "A1>5" split around a neutral ">" and rendered
        // as "5>A1" in Persian text.
        // Prefix: sign/currency in either order ("$-50", "-$50",
        // "€50"), phone "+", formula "=", or an opening bracket;
        // trailing: "%", "C#", "C++" or a closing bracket. Without
        // these the symbol stays outside the isolate and renders on
        // the wrong side of the run in RTL text.
        // U+2212 minus and U+066A Arabic percent are what models
        // actually emit: without them the sign/percent stayed outside
        // the isolate and rendered on the wrong side in RTL text.
        // A quoted sheet name ('My Sheet'!A1) is one run: splitting
        // at the quote stranded the opening quote outside.
        // Synced with TextDirection.IsStrongLtr: Ogham, Canadian
        // Ext., Cyrillic Ext-C, Glagolitic, Bamum, Latin Ext-C/D/E,
        // Cherokee lowercase, Georgian small/Mtavruli, Limbu/Tai
        // Le/New Tai Lue, Ethiopic ext., Lisu, Myanmar/Meetei ext.,
        // Hangul/Bopomofo/Katakana compat, CJK compat and halfwidth
        // Hangul voted LTR for direction but were not isolated, so
        // a multi-word phrase in them split and reversed in a
        // Persian paragraph.
        private const string LtrChars = @"[A-Za-z0-9\u00AA\u00B5\u00B9\u00BA\u00BC-\u00BE\u00C0-\u024F\u0250-\u02FF\u1D00-\u1D7F\u0370-\u03FF\u0400-\u04FF\u0500-\u052F\u0530-\u058F\u0900-\u097F\u0980-\u09FF\u0A00-\u0A7F\u0A80-\u0AFF\u0B00-\u0B7F\u0B80-\u0BFF\u0C00-\u0C7F\u0C80-\u0CFF\u0D00-\u0D7F\u0D80-\u0DFF\u0E00-\u0E7F\u0E80-\u0EFF\u0F00-\u0FFF\u1000-\u109F\u10A0-\u10FF\u1100-\u11FF\u1200-\u137F\u1380-\u139F\u13A0-\u13FF\u1400-\u169F\u16A0-\u16FF\u1700-\u177F\u1780-\u17FF\u1800-\u18FF\u1900-\u19CF\u1A00-\u1AFF\u1B00-\u1B7F\u1B80-\u1BBF\u1BC0-\u1BFF\u1C00-\u1C8F\u1C90-\u1CBF\u1E00-\u1FFF\u2C00-\u2C7F\u2C80-\u2CFF\u2D00-\u2D2F\u2D30-\u2D7F\u2D80-\u2DDF\u3040-\u30FF\u3105-\u312F\u3131-\u318E\u31A0-\u31BF\u31F0-\u31FF\u3400-\u4DBF\u4E00-\u9FFF\uA000-\uA4FF\uA500-\uA63F\uA640-\uA6FF\uA720-\uA7FF\uA800-\uA82F\uA880-\uA8DF\uA900-\uA92F\uA930-\uA95F\uA960-\uA97F\uA980-\uA9FF\uAA00-\uAA7F\uAA80-\uAADF\uAAE0-\uAAFF\uAB00-\uAB2F\uAB30-\uAB6F\uAB70-\uABBF\uABC0-\uABFF\uAC00-\uD7AF\uF900-\uFAFF\uFB00-\uFB06\uFB13-\uFB17\u2070-\u2079\u2080-\u2089\u0660-\u0669\u06F0-\u06F9\uFF10-\uFF19\u249C-\u24E9\u2E80-\u2FDF\uA8E0-\uA8FF\uD7B0-\uD7FF\uFF21-\uFF5A\uFF66-\uFF9D\uFFA0-\uFFDC]";
        // Supplementary-plane LTR scripts (mirror of
        // TextDirection.IsLtrScriptCodePoint): only supplementary
        // RTL was isolated, so a math-alphanumeric / Deseret /
        // Old Italic / CJK Ext-B phrase split and reversed in
        // Persian text exactly like the Adlam case SuppRtl fixed.
        private const string SuppLtr =
            @"(?:\uD800[\uDF00-\uDF9F]|[\uD801\uD804\uD805\uD808\uD80C][\uDC00-\uDFFF]|\uD806[\uDC00-\uDCFF\uDDA0-\uDFFF]|\uD807[\uDC00-\uDC6F\uDD00-\uDFFF]|\uD809[\uDC00-\uDCFF]|\uD80D[\uDC00-\uDCFF]|\uD811[\uDC00-\uDE7F]|[\uD81A-\uD822][\uDC00-\uDFFF]|\uD823[\uDC00-\uDDFF]|\uD82C[\uDC00-\uDEFF]|\uD82F[\uDC00-\uDC9F]|\uD835[\uDC00-\uDFFF]|\uD837[\uDF00-\uDFFF]|\uD838[\uDC30-\uDC8F]|\uD839[\uDCD0-\uDCFF\uDFE0-\uDFFF]|[\uD840-\uD888][\uDC00-\uDFFF])";
        private const string LtrUnit = @"(?:" + LtrChars + @"|" + SuppLtr + @")";
        // Operator/unit forms models emit constantly (25°C, CO2
        // with subscript, 5-3 with U+2212, A -> B, x >= 5, 50EUR)
        // split into two isolates that visually reverse in
        // Persian text; infix operators, sub/superscripts and
        // suffix degree/currency stay inside the one isolate.
        // Fa grouped/decimal separators (U+066C/U+066B, what
        // FormatCount itself emits: ۱٬۰۰۰ / ۳٫۱۴) are inner
        // separators like ','/'.': without them the number
        // split into two isolates around the neutral mark.
        // A leading Arabic percent (٪۵۰) is a prefix like '%'.
        private const string LtrWord =
            @"(?:'[^'\r\n]{1,80}'![A-Za-z0-9$]+|(?:[$€£¥][+\-\u2212]?|[+\-\u2212]?[$€£¥]?|=|\u221A|\u00A7|[@#%\u066A]|[\{\[""\u201C])?" + LtrUnit + @"+(?:[-_.,/\\:=+*()@%#?&~$'’<>;!^|\[\]{}\u2212\u2013\u2014\u2190-\u2199\u2264\u2265\u2260\u2248\u00B1\u00B0\u00B7\u00B2\u00B3\u221E\u066B\u066C]+" + LtrUnit + @"+)*(?:%|\u066A|\u00B0|\u2030|\u2122|\u00AE|\u00A9|\u00A2|\u00B2|\u00B3|\u221E|#{1,2}|\+\+|[$€£¥)\]}""\u201D])?)";
        // Words also join across punctuation+space ("Hello, world",
        // "Hello: world", "Hello — world"): joining only on bare
        // spaces split those into two isolates that lay out
        // right-to-left in a Persian paragraph.
        private static readonly Regex LtrRun = new Regex(
            LtrWord + @"(?:(?:[ \t]+|[ \t]*[,;:.!?][ \t]+|[ \t]+[\u2014\u2013\-][ \t]+|[ \t]+(?:/|\+|=|&|\||->|=>|[\u2190-\u2199\u2264\u2265\u2260\u2248\u00B1\u00D7\u00F7\u2212])[ \t]+)" + LtrWord + @")*",
            RegexOptions.Compiled);
        // Persian runs, anchored on STRONG RTL letters at both ends (same
        // ranges as TextDirection.IsStrongRtl): a lone "؟", "،" or "۱۲۳"
        // in English text is weak/neutral and must not be wrapped, while
        // "سلام، دنیا" stays one run. ZWNJ/ZWJ (U+200C/U+200D) stay
        // inside: "می‌شود" split at the ZWNJ breaks its joining.
        private const string StrongRtl =
            @"[\u05D0-\u05EA\u05F0-\u05F2\u0620-\u063F\u0641-\u064A\u066E-\u06D5\u06E5-\u06E6\u06EE-\u06EF\u06FA-\u06FC\u06FF\u0700-\u074F\u0750-\u077F\u0800-\u089F\u0780-\u07BF\u07C0-\u07FF\u08A0-\u08FF\uFB1D-\uFB4F\uFB50-\uFBC1\uFBD3-\uFD3F\uFD50-\uFD8F\uFD92-\uFDC7\uFDF0-\uFDFB\uFE70-\uFEFC]";
        // Supplementary RTL scripts (Adlam U+1E900, Imperial
        // Aramaic..Elymaic U+10840-10FFF, Arabic Math U+1EE00):
        // BMP-only matching left them unisolated in English text
        // even though TextDirection detects them. Surrogate-pair
        // alternatives; a run is strong (inner* strong)* so a
        // multi-word Adlam phrase is ONE isolate and trailing
        // spaces/punctuation stay outside.
        private const string SuppRtl =
            // Cypriot/Lydian/Meroitic (U+10800/10920/10980) are
            // bidi-R too: they were classified LTR and unisolated.
            @"(?:\uD802[\uDC00-\uDFFF]|\uD803[\uDC00-\uDFFF]|\uD806[\uDD00-\uDD5F]|\uD807[\uDC70-\uDCBF]|\uD83A[\uDC00-\uDD5F]|\uD83B[\uDE00-\uDEFF])";
        private const string StrongRtlAny =
            @"(?:" + StrongRtl + @"|" + SuppRtl + @")";
        // ASCII digits/dates/times between Persian words stay
        // inside the one isolate: splitting "سلام 123 دنیا" into
        // two isolates laid them out in the wrong order.
        // Inner also carries «» quotes, brackets and Latin
        // sentence punctuation ("سلام «دنیا» خداحافظ", "سلام،
        // دنیا! خداحافظ" split into 3 isolates that reversed),
        // plus ONE embedded Latin token ("سلام GPT دنیا"):
        // more than one Latin word between Persian words is an
        // English clause, not part of the Persian phrase.
        private static readonly Regex RtlRun = new Regex(
            StrongRtlAny +
            @"(?:[\u0590-\u08FF\u200C\u200D \t0-9.,:%/\-«»!?;…—()\[\]{}""']*" +
            @"(?:[A-Za-z0-9]+(?:[-_.][A-Za-z0-9]+)*" +
            @"[\u0590-\u08FF\u200C\u200D \t0-9.,:%/\-«»!?;…—()\[\]{}""']*)?" +
            StrongRtlAny + @")*",
            RegexOptions.Compiled);

        /// <summary>Wrap LTR runs for safe embedding in Persian (RTL) text.</summary>
        public static string IsolateLtr(string text)
        {
            return Isolate(text, Lri, LtrRun);
        }

        /// <summary>Wrap Persian runs for safe embedding in English (LTR) text.</summary>
        public static string IsolateRtl(string text)
        {
            return Isolate(text, Rli, RtlRun);
        }

        /// <summary>Remove bidi override/embedding/isolate controls and
        /// other format characters (keeping ZWNJ/ZWJ, which Persian
        /// orthography needs) from text shown for approval. A model-
        /// supplied preview carrying U+202E can visually reverse a URL,
        /// path or formula so the user approves something other than
        /// what will be applied.</summary>
        public static string StripSpoofingControls(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\u200C' || c == '\u200D') { sb.Append(c); continue; }
                // Raw controls (ESC/NUL/DEL/C1) are not Format:
                // a model code block carried terminal escapes
                // into the copyable bubble. Tab/newline stay.
                if (char.IsControl(c) && c != '\t' && c != '\n' &&
                    c != '\r') continue;
                // Reserved Default-Ignorables are Cn, not Format,
                // so they survived despite being invisible.
                if (c == '\u2065' || (c >= '\uFFF0' && c <= '\uFFF8'))
                    continue;
                // Non-Format invisibles SafeDisplayName already
                // strips as blank-row spoofing (CGJ, Hangul
                // fillers, braille blank, Khmer inherent, object
                // replacement) survived here, so an approval
                // preview path/formula could carry characters
                // the user cannot see. U+FE0F stays (emoji).
                if ((c >= '\uFE00' && c <= '\uFE0E') ||
                    (c >= '\u180B' && c <= '\u180D') ||
                    c == '\u034F' || c == '\u2800' ||
                    c == '\uFFFC' || c == '\u115F' ||
                    c == '\u1160' || c == '\u3164' ||
                    c == '\uFFA0' ||
                    (c >= '\u17B4' && c <= '\u17B5'))
                    continue;
                if (char.IsHighSurrogate(c) && i + 1 < text.Length &&
                    char.IsLowSurrogate(text[i + 1]))
                {
                    int cp = char.ConvertToUtf32(c, text[i + 1]);
                    if (cp == 0xE0000 ||
                        (cp >= 0xE0002 && cp <= 0xE001F) ||
                        (cp >= 0xE0080 && cp <= 0xE00FF) ||
                        // Supplementary variation selectors are
                        // Mn, not Format: invisible in a preview.
                        (cp >= 0xE0100 && cp <= 0xE0FFF))
                    { i++; continue; }
                }
                // (string, index) overload: the char overload reports
                // Surrogate for supplementary-plane format characters
                // (tag chars U+E0000-E007F, shorthand controls), so
                // invisible tag text survived the strip.
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(text, i) ==
                    System.Globalization.UnicodeCategory.Format)
                {
                    if (char.IsHighSurrogate(c) && i + 1 < text.Length &&
                        char.IsLowSurrogate(text[i + 1])) i++;
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }


        /// <summary>Display form of a remote-supplied name (model id,
        /// provider name from a provider's /models list): spoofing
        /// controls stripped, whitespace/newlines collapsed to one
        /// space (a newline in a menu row fakes a second row), and
        /// length bounded so a hostile name cannot blow up layout.
        /// Display only — the stored/selected value is untouched.</summary>
        public static string SafeDisplayName(string name)
        {
            string clean = StripSpoofingControls(name ?? "");
            var sb = new StringBuilder(clean.Length);
            bool pendingSpace = false;
            for (int i = 0; i < clean.Length; i++)
            {
                char c = clean[i];
                // Supplementary variation selectors U+E0100-E01EF
                // are surrogate pairs: the char loop never saw the
                // code point, so a name of only those (or one
                // embedded in a model id) survived invisible.
                if (char.IsHighSurrogate(c) && i + 1 < clean.Length &&
                    char.IsLowSurrogate(clean[i + 1]))
                {
                    int cp = char.ConvertToUtf32(c, clean[i + 1]);
                    if (cp >= 0xE0100 && cp <= 0xE01EF) { i++; continue; }
                }
                // Invisible non-format characters survived: variation
                // selectors (U+FE00-FE0F, U+E0100-E01EF), combining
                // grapheme joiner U+034F, Mongolian vowel separators
                // U+180B-180D, braille blank U+2800, Hangul fillers
                // U+115F/U+1160/U+3164/U+FFA0, Khmer inherent
                // U+17B4-17B5 and object replacement U+FFFC are
                // Mn/Lo/So, not Format, so a remote name of only
                // those rendered as a blank, unidentifiable row.
                if ((c >= '\uFE00' && c <= '\uFE0F') ||
                    c == '\u034F' || c == '\u2800' || c == '\uFFFC' ||
                    c == '\u115F' || c == '\u1160' || c == '\u3164' ||
                    c == '\uFFA0' ||
                    (c >= '\u17B4' && c <= '\u17B5') ||
                    // U+180E vowel separator: Zs since Unicode 6.3,
                    // not Format and not Char.IsWhiteSpace on
                    // .NET Framework, so it survived as a blank name.
                    c == '\u180E' ||
                    (c >= '\u180B' && c <= '\u180D') || c == '\u180F')
                    continue;
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }
                if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
                sb.Append(c);
            }
            // A name of only ZWNJ/ZWJ (kept for Persian joining)
            // is still a blank row; edge joiners join nothing.
            string text = sb.ToString()
                .Trim(' ', '\u200C', '\u200D');
            // Only combining marks / tatweel: still a blank
            // row, return empty so callers can substitute.
            bool hasBase = false;
            foreach (char c in text)
                if (char.IsLetterOrDigit(c)) { hasBase = true; break; }
            if (!hasBase) return "";
            const int MaxDisplay = 120;
            if (text.Length > MaxDisplay)
            {
                int cut = MaxDisplay;
                // Never split a surrogate pair at the cut.
                if (char.IsHighSurrogate(text[cut - 1])) cut--;
                text = text.Substring(0, cut) + "\u2026";
            }
            return text;
        }

        private static readonly Regex DomainToken = new Regex(
            @"[A-Za-z0-9\u00C0-\u024F\u0370-\u04FF\u0530-\u08FF\u10A0-\u10FF\u0250-\u02AF\u1D00-\u1D7F]" +
            @"(?:[A-Za-z0-9\u00C0-\u024F\u0370-\u04FF\u0590-\u08FF-]*" +
            @"[A-Za-z0-9\u00C0-\u024F\u0370-\u04FF\u0530-\u08FF\u10A0-\u10FF\u0250-\u02AF\u1D00-\u1D7F])?" +
            @"(?:\.[A-Za-z0-9\u00C0-\u024F\u0370-\u04FF\u0530-\u08FF\u10A0-\u10FF\u0250-\u02AF\u1D00-\u1D7F]" +
            @"(?:[A-Za-z0-9\u00C0-\u024F\u0370-\u04FF\u0590-\u08FF-]*" +
            @"[A-Za-z0-9\u00C0-\u024F\u0370-\u04FF\u0530-\u08FF\u10A0-\u10FF\u0250-\u02AF\u1D00-\u1D7F])?)+",
            RegexOptions.Compiled);
        private static readonly Regex EmailToken = new Regex(
            @"[^\s@<>\[\]()]+@[^\s@<>\[\]()]+\.[^\s@<>\[\]()]+",
            RegexOptions.Compiled);

        /// <summary>Host/address that must be shown visibly next to a
        /// link whose label itself looks like a different host, URL
        /// or email ("[google.com](https://evil.example)" — the
        /// tooltip alone is never seen on touch/keyboard, and a
        /// subdomain spoof "google.com.evil.example" reads as
        /// google.com). Null when the label is plain text or honest.
        /// www.-only differences are honest; any other difference,
        /// including a punycode (xn--) real host behind a Unicode
        /// label, discloses the real host.</summary>
        public static string DeceptiveLinkHost(string label, string url)
        {
            Uri uri;
            if (string.IsNullOrEmpty(url) ||
                !Uri.TryCreate(url, UriKind.Absolute, out uri))
                return null;
            // Analyze the VISIBLE label: ZWNJ/ZWJ inside a host
            // ("google\u200C.com") and emphasis around the dot
            // ("google**.**com") both read as google.com but
            // broke the domain token, so no host was disclosed.
            // The label RENDERS entity-decoded ("google&#46;com"
            // and "&#103;oogle.com" show as google.com) but was
            // analysed raw, so no host was disclosed. Decode the
            // visible form first, then strip any spoofing control
            // an entity smuggled in.
            string visible = label ?? "";
            try
            {
                visible = System.Net.WebUtility.HtmlDecode(visible);
            }
            catch { }
            // Invisible/combining chars before the dot
            // ("google\uFE0F.com", CGJ, FVS, acute, NUL) render
            // as google.com but broke the domain token. Strip
            // Default-Ignorables and combining marks in the
            // ANALYSIS only; FormKC folds styled letters
            // (math/circled/modifier/fullwidth) to ASCII.
            var analysis = new StringBuilder(visible.Length);
            for (int i = 0; i < visible.Length; i++)
            {
                char c = visible[i];
                var cat = System.Globalization.CharUnicodeInfo
                    .GetUnicodeCategory(visible, i);
                // U+02D9 dot above is Mn but reads as the host
                // dot; keep it for dot normalization below.
                if (c != '\u02D9' &&
                    (cat == System.Globalization.UnicodeCategory.NonSpacingMark ||
                    cat == System.Globalization.UnicodeCategory.EnclosingMark))
                {
                    if (char.IsHighSurrogate(c) &&
                        i + 1 < visible.Length &&
                        char.IsLowSurrogate(visible[i + 1])) i++;
                    continue;
                }
                analysis.Append(c == '\u02D9' ? '.' : c);
            }
            string clean = StripSpoofingControls(
                    analysis.ToString()
                        .Normalize(NormalizationForm.FormKC)).Trim()
                .Replace("\u200C", "").Replace("\u200D", "")
                .Replace("*", "").Replace("_.", ".")
                .Replace("._", ".").Trim('_')
                .Replace("~", "").Replace("`", "")
                // Defanged / look-alike dots read as a domain:
                // "google[.]com", "google(.)com".
                .Replace("[.]", ".").Replace("(.)", ".")
                .Replace("{.}", ".");
            // Defanged word form: "google[dot]com", "google(dot)com".
            clean = Regex.Replace(clean,
                @"[\[\({]dot[\]\)}]", ".",
                RegexOptions.IgnoreCase);
            // Spaced / bare-word dots read as the claimed host:
            // "google . com", "google. com", "google dot com".
            // Known-TLD guard keeps a sentence ("Hello . World")
            // from becoming a host claim.
            clean = Regex.Replace(clean,
                @"\b([A-Za-z0-9][A-Za-z0-9-]*)\s*\.\s+" +
                @"(com|net|org|io|co|dev|app|me|info|biz|xyz|ai|chat|gg|tech|cloud|tv|cc|ly|to|gov|edu|eu|cn|jp|in|au|ca|es|it|nl|ru|tr|ae|sa|pk|" +
                @"site|online|af|ir|uk|de|fr)\b",
                "$1.$2", RegexOptions.IgnoreCase);
            clean = Regex.Replace(clean,
                @"\b([A-Za-z0-9][A-Za-z0-9-]*)\s+\.\s*" +
                @"(com|net|org|io|co|dev|app|me|info|biz|xyz|ai|chat|gg|tech|cloud|tv|cc|ly|to|gov|edu|eu|cn|jp|in|au|ca|es|it|nl|ru|tr|ae|sa|pk|" +
                @"site|online|af|ir|uk|de|fr)\b",
                "$1.$2", RegexOptions.IgnoreCase);
            clean = Regex.Replace(clean,
                @"\b([A-Za-z0-9][A-Za-z0-9-]*)\s+dot\s+" +
                @"(com|net|org|io|co|dev|app|me|info|biz|xyz|ai|chat|gg|tech|cloud|tv|cc|ly|to|gov|edu|eu|cn|jp|in|au|ca|es|it|nl|ru|tr|ae|sa|pk|" +
                @"site|online|af|ir|uk|de|fr)\b",
                "$1.$2", RegexOptions.IgnoreCase);
            // Fullwidth ASCII ("ｇｏｏｇｌｅ．ｃｏｍ") and
            // ideographic / one-dot-leader dots ("google。com",
            // "google․com") read as the claimed host but broke
            // the ASCII domain token.
            var normalized = new StringBuilder(clean.Length);
            foreach (char c in clean)
            {
                if (c >= '\uFF01' && c <= '\uFF5E')
                    normalized.Append((char)(c - 0xFEE0));
                else if (c == '\u3002' || c == '\u2024' ||
                         c == '\uFF61' || c == '\u00B7' ||
                         c == '\u30FB' || c == '\u2027' ||
                         c == '\u0387' || c == '\uFE52' ||
                         c == '\u0589' || c == '\u1361' ||
                         c == '\u16EB' || c == '\u2022' ||
                         c == '\u22C5' || c == '\u2219' ||
                         c == '\u02D9' || c == '\u1362' ||
                         c == '\u1803' || c == '\u166E' ||
                         c == '\u104B' || c == '\u2E31' ||
                         c == '\uFE12')
                    // Halfwidth/middle/katakana/hyphenation dots,
                    // small/Armenian full stops, Ethiopic wordspace
                    // and runic single punctuation read as the
                    // claimed host's dot too.
                    normalized.Append('.');
                else
                    normalized.Append(c);
            }
            clean = normalized.ToString();
            if (clean.Length == 0) return null;
            if (string.Equals(clean, url, StringComparison.OrdinalIgnoreCase))
                return null;
            bool mail = string.Equals(uri.Scheme, Uri.UriSchemeMailto,
                StringComparison.OrdinalIgnoreCase);
            if (mail)
            {
                // Uri splits mailto:user@host into UserInfo+Host;
                // AbsolutePath is empty for that form.
                string address = uri.Host.Length > 0
                    ? uri.UserInfo + "@" + uri.Host
                    : uri.AbsolutePath;
                // EVERY claimed address/host counts, not the
                // first token: "v0.2 google.com" and a bare
                // domain label on a mailto both slipped past.
                foreach (string claimed in ClaimedHosts(clean))
                {
                    if (claimed.IndexOf('@') >= 0)
                    {
                        if (!string.Equals(claimed, address,
                                StringComparison.OrdinalIgnoreCase))
                            return address;
                    }
                    else if (!HostEquals(claimed, uri.Host))
                        return address;
                }
                return null;
            }
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp,
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps,
                    StringComparison.OrdinalIgnoreCase))
                return null;
            string realHost = uri.IdnHost;
            if (realHost.Length == 0) realHost = uri.Host;
            // Hostless ("https:evil.example"): nothing honest
            // to disclose; returning "" appended a bare " ()".
            if (realHost.Length == 0) return null;
            // Host-like userinfo: "https://google.com@evil.example"
            // and bare "google.com@evil.example" read as google.com
            // while the real host is evil.example; the claimed-host
            // scan below only compared the part after '@'. A dotted
            // e-mail local part ("first.last@google.com") is honest:
            // bare form requires a known TLD on the left, URL form
            // (scheme present) always counts.
            foreach (Match ui in Regex.Matches(clean,
                @"([A-Za-z0-9][A-Za-z0-9-]*(?:\.[A-Za-z0-9][A-Za-z0-9-]*)+)@" +
                @"([A-Za-z0-9][A-Za-z0-9-]*(?:\.[A-Za-z0-9][A-Za-z0-9-]*)+)"))
            {
                string left = ui.Groups[1].Value;
                string leftTld = left.Substring(
                    left.LastIndexOf('.') + 1).ToLowerInvariant();
                bool knownTld = (" com net org io co dev app me info " +
                    "biz xyz ai chat gg tech cloud tv cc ly to gov edu eu cn jp in au ca es it nl ru tr ae sa pk site online af ir uk de fr ").IndexOf(
                    " " + leftTld + " ", StringComparison.Ordinal) >= 0;
                bool urlForm = clean.IndexOf("://",
                    StringComparison.Ordinal) >= 0;
                if ((urlForm || knownTld) &&
                    !HostEquals(left, realHost))
                    return realHost;
            }
            foreach (string claimed in ClaimedHosts(clean))
            {
                string host = claimed;
                int at = host.IndexOf('@');
                if (at >= 0) host = host.Substring(at + 1);
                if (!HostEquals(host, realHost)) return realHost;
            }
            return null;
        }

        private static bool HostEquals(string claimed, string real)
        {
            claimed = (claimed ?? "").TrimEnd('.').ToLowerInvariant();
            real = (real ?? "").TrimEnd('.').ToLowerInvariant();
            // www.-only differences are honest.
            return claimed == real ||
                   claimed == "www." + real ||
                   "www." + claimed == real;
        }

        // Every host/address the label claims, in reading
        // order. Version-like tokens ("v0.2", "3.5") are not
        // host claims and are skipped, never masking a later
        // real claim.
        private static System.Collections.Generic.List<string>
            ClaimedHosts(string clean)
        {
            var found =
                new System.Collections.Generic.List<
                    System.Collections.Generic.KeyValuePair<int, string>>();
            var emailSpans =
                new System.Collections.Generic.List<int[]>();
            foreach (Match m in EmailToken.Matches(clean))
            {
                // Sentence punctuation abutting an honest address
                // ("write to ali@example.com.") was swallowed into
                // the token and false-disclosed the real address.
                string email = m.Value.TrimEnd(
                    '.', ',', ';', ':', '!', '?');
                found.Add(new System.Collections.Generic
                    .KeyValuePair<int, string>(m.Index, email));
                emailSpans.Add(new[] { m.Index, m.Index + m.Length });
            }
            // Single-label and IP-literal claims: "localhost"
            // and "[::1]" have no dot/@, so no host was
            // claimed and a deceptive label disclosed nothing,
            // while "127.0.0.1" was disclosed via the IP path.
            foreach (Match m in Regex.Matches(clean,
                @"\[[0-9A-Fa-f:]+\]|(?i)\blocalhost\b(?::\d+)?" +
                @"|(?<![0-9A-Fa-f:])(?:[0-9A-Fa-f]{0,4}:){0,7}" +
                @"::[0-9A-Fa-f:]{0,45}(?![0-9A-Fa-f:])"))
            {
                string claimed = m.Value.Trim('[', ']');
                int portAt = claimed.IndexOf(':');
                if (claimed.StartsWith("localhost",
                        StringComparison.OrdinalIgnoreCase) &&
                    portAt > 0)
                    claimed = claimed.Substring(0, portAt);
                found.Add(new System.Collections.Generic
                    .KeyValuePair<int, string>(m.Index, claimed));
            }
            foreach (Match m in DomainToken.Matches(clean))
            {
                bool insideEmail = false;
                foreach (int[] span in emailSpans)
                    if (m.Index >= span[0] && m.Index < span[1])
                    { insideEmail = true; break; }
                if (!insideEmail)
                    found.Add(new System.Collections.Generic
                        .KeyValuePair<int, string>(m.Index, m.Value));
            }
            found.Sort((a, b) => a.Key.CompareTo(b.Key));
            var result = new System.Collections.Generic.List<string>();
            foreach (var pair in found)
            {
                string host = pair.Value;
                int at = host.IndexOf('@');
                if (at >= 0) host = host.Substring(at + 1);
                host = host.TrimEnd('.').ToLowerInvariant();
                int lastDot = host.LastIndexOf('.');
                string tld = lastDot >= 0
                    ? host.Substring(lastDot + 1) : "";
                bool letterTld = tld.Length >= 2;
                foreach (char c in tld)
                    if (!char.IsLetter(c)) letterTld = false;
                System.Net.IPAddress ip;
                if (!letterTld &&
                    host != "localhost" &&
                    !System.Net.IPAddress.TryParse(host, out ip))
                    continue;
                result.Add(pair.Value);
            }
            return result;
        }

        /// <summary>Isolate the foreign-direction runs for the selected UI language.</summary>
        public static string ForUi(string text, bool persianUi)
        {
            // Strip model-supplied embedding/override/isolate
            // controls first (U+202E visually reverses bubble
            // text); our own isolates are added after. ZWNJ/ZWJ
            // survive inside StripSpoofingControls.
            string clean = StripSpoofingControls(text ?? "");
            return persianUi ? IsolateLtr(clean) : IsolateRtl(clean);
        }

        /// <summary>Count with thousands grouping in UI style
        /// (en 1,000 / fa ۱٬۰۰۰): the string tables group their
        /// numbers (65,536 / ۶۵٬۵۳۶) but code-formatted counts did
        /// not, so "1000 models" sat beside grouped table text.</summary>
        public static string FormatCount(long value, bool persianUi)
        {
            // No Math.Abs: long.MinValue has no positive twin.
            string digits = value.ToString(
                System.Globalization.CultureInfo.InvariantCulture)
                .TrimStart('-');
            var grouped = new StringBuilder(digits.Length + 4);
            for (int i = 0; i < digits.Length; i++)
            {
                if (i > 0 && (digits.Length - i) % 3 == 0)
                    grouped.Append(persianUi ? '\u066C' : ',');
                grouped.Append(digits[i]);
            }
            string text = (value < 0 ? "-" : "") + grouped.ToString();
            return LocalizeDigits(text, persianUi);
        }

        /// <summary>
        /// Persian UI writes its own digits (۰-۹) in the string tables, so
        /// code-formatted counts/times must too — a Latin "14:30" or "(12)"
        /// in an otherwise Persian pane is a half-localized leak. Apply
        /// only to pure number/time text we format ourselves, never to
        /// model ids, addresses or version strings (v0.2 stays Latin).
        /// </summary>
        public static string LocalizeDigits(string text, bool persianUi)
        {
            if (!persianUi || string.IsNullOrEmpty(text)) return text ?? "";
            var result = new StringBuilder(text.Length);
            foreach (char c in text)
                // Arabic-Indic digits (٠١٢) are not Persian
                // digits (۰۱۲): a count formatted from a model/
                // locale string kept the Arabic forms in a
                // Persian pane.
                result.Append(c >= '0' && c <= '9'
                    ? (char)('\u06F0' + (c - '0'))
                    : c >= '\u0660' && c <= '\u0669'
                        ? (char)('\u06F0' + (c - '\u0660')) : c);
            return result.ToString();
        }

        // Span-aware so partially isolated text is completed instead of
        // returned untouched: spans already wrapped in EITHER isolate are
        // copied verbatim (idempotent, nesting counted), the rest is
        // processed normally. An unterminated isolate is closed at the
        // end instead of leaking its direction into following text, and
        // a stray PDI (which would pop the surrounding context) is dropped.
        private static string Isolate(string text, string open, Regex run)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (text.IndexOf(Lri, StringComparison.Ordinal) < 0 &&
                text.IndexOf(Rli, StringComparison.Ordinal) < 0 &&
                text.IndexOf(Fsi, StringComparison.Ordinal) < 0 &&
                text.IndexOf(Pdi, StringComparison.Ordinal) < 0)
                return run.Replace(text, m => WrapRun(m.Value, open));

            var result = new StringBuilder(text.Length + 16);
            int pos = 0;
            while (pos < text.Length)
            {
                int start = NextIsolateMark(text, pos);
                if (start < 0)
                {
                    result.Append(run.Replace(text.Substring(pos), m => WrapRun(m.Value, open)));
                    break;
                }
                if (start > pos)
                    result.Append(run.Replace(text.Substring(pos, start - pos), m => WrapRun(m.Value, open)));
                if (text[start] == Pdi[0])
                {
                    pos = start + 1; // stray PDI: drop it
                    continue;
                }
                int depth = 0;
                int i = start;
                while (i < text.Length)
                {
                    char c = text[i];
                    if (c == Lri[0] || c == Rli[0] || c == Fsi[0]) depth++;
                    else if (c == Pdi[0] && --depth == 0) { i++; break; }
                    i++;
                }
                result.Append(text.Substring(start, i - start));
                // Close EVERY unterminated level: one PDI for nested
                // isolates still leaks the outer direction onwards.
                for (int d = 0; d < depth; d++) result.Append(Pdi);
                pos = i;
            }
            return result.ToString();
        }

        private static int NextIsolateMark(string text, int pos)
        {
            int best = -1;
            foreach (string mark in new[] { Lri, Rli, Fsi, Pdi })
            {
                int found = text.IndexOf(mark, pos, StringComparison.Ordinal);
                if (found >= 0 && (best < 0 || found < best)) best = found;
            }
            return best;
        }

        private static string WrapRun(string value, string open)
        {
            // "(GPT-4o)" in Persian text: the run regex grabs "GPT-4o)"
            // but not the opening paren; isolating the lone ")" scrambles
            // the pair, so an unmatched trailing paren stays outside.
            string suffix = "";
            // Same for ']' and '}': the trailing-bracket alternative
            // grabs them even when the opener is outside the run
            // ("[see GPT]" splits at the space in some contexts,
            // "GPT]" alone), and isolating a lone closer scrambles
            // the pair exactly like the lone ')' did.
            while (value.Length > 1)
            {
                char last = value[value.Length - 1];
                char opener = last == ')' ? '(' :
                              last == ']' ? '[' :
                              last == '}' ? '{' : '\0';
                if (opener == '\0' || value.IndexOf(opener) >= 0) break;
                value = value.Substring(0, value.Length - 1);
                suffix = last + suffix;
            }
            return open + value + Pdi + suffix;
        }
    }
}
