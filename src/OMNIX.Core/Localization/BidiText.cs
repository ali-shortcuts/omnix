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
        private const string LtrChars = @"[A-Za-z0-9\u00C0-\u024F\u0370-\u03FF\u0400-\u04FF\u0530-\u058F\u10A0-\u10FF\u1E00-\u1FFF\u2C80-\u2CFF\u3040-\u30FF\u3400-\u4DBF\u4E00-\u9FFF\uAC00-\uD7AF\uFF21-\uFF5A]";
        private const string LtrWord =
            @"(?:'[^'\r\n]{1,80}'![A-Za-z0-9$]+|(?:[$€£¥][+\-\u2212]?|[+\-\u2212]?[$€£¥]?|=|[\{\[])?" + LtrChars + @"+(?:[-_.,/\\:=+*()@%#?&~$'’<>;!^|\[\]{}]+" + LtrChars + @"+)*(?:%|\u066A|#{1,2}|\+\+|[$)\]}])?)";
        // Words also join across punctuation+space ("Hello, world",
        // "Hello: world", "Hello — world"): joining only on bare
        // spaces split those into two isolates that lay out
        // right-to-left in a Persian paragraph.
        private static readonly Regex LtrRun = new Regex(
            LtrWord + @"(?:(?:[ \t]+|[ \t]*[,;:.!?][ \t]+|[ \t]+[\u2014\u2013\-][ \t]+)" + LtrWord + @")*",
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
            @"(?:\uD802[\uDC40-\uDD1F\uDE00-\uDFFF]|\uD803[\uDC00-\uDFFF]|\uD83A[\uDC00-\uDD5F]|\uD83B[\uDE00-\uDEFF])";
        private const string StrongRtlAny =
            @"(?:" + StrongRtl + @"|" + SuppRtl + @")";
        private static readonly Regex RtlRun = new Regex(
            StrongRtlAny + @"(?:[\u0590-\u08FF\u200C\u200D \t,.;:!?]*" + StrongRtlAny + @")*",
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
            {
                // ASCII and Arabic-Indic (\u0660-\u0669) digits both
                // become Persian digits; a mixed ١٢۳ count is a leak.
                if (c >= '0' && c <= '9')
                    result.Append((char)('\u06F0' + (c - '0')));
                else if (c >= '\u0660' && c <= '\u0669')
                    result.Append((char)('\u06F0' + (c - '\u0660')));
                else result.Append(c);
            }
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
