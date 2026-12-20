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
        private const string Pdi = "\u2069"; // POP DIRECTIONAL ISOLATE

        // Latin/digit runs incl. inner separators: "GPT-4o", "16.0.17928",
        // "C:\Users\a", "=SUM(A1:A5)", "a@b.com", "https://x.y/?a=b&c=d",
        // "50%". Trailing sentence punctuation stays outside the isolate.
        private static readonly Regex LtrRun = new Regex(
            @"[A-Za-z0-9][A-Za-z0-9\-_\./\\:=+*()@%#?&~]*[A-Za-z0-9\)%]|[A-Za-z0-9]",
            RegexOptions.Compiled);
        // Persian runs. ZWNJ/ZWJ (U+200C/U+200D) must stay inside the
        // isolate: "می‌شود" split at the ZWNJ into two isolates breaks the
        // joining the ZWNJ exists to control.
        private static readonly Regex RtlRun = new Regex(
            @"[\u0600-\u06FF][\u0600-\u06FF\u200C\u200D \t]*[\u0600-\u06FF]|[\u0600-\u06FF]",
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

        /// <summary>Isolate the foreign-direction runs for the selected UI language.</summary>
        public static string ForUi(string text, bool persianUi)
        {
            return persianUi ? IsolateLtr(text) : IsolateRtl(text);
        }

        // Span-aware so partially isolated text is completed instead of
        // returned untouched: spans already wrapped in the same isolate are
        // copied verbatim (idempotent), the rest is processed normally.
        private static string Isolate(string text, string open, Regex run)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (text.IndexOf(open, StringComparison.Ordinal) < 0)
                return run.Replace(text, m => WrapRun(m.Value, open));

            var result = new StringBuilder(text.Length + 16);
            int pos = 0;
            while (pos < text.Length)
            {
                int start = text.IndexOf(open, pos, StringComparison.Ordinal);
                if (start < 0)
                {
                    result.Append(run.Replace(text.Substring(pos), m => WrapRun(m.Value, open)));
                    break;
                }
                if (start > pos)
                    result.Append(run.Replace(text.Substring(pos, start - pos), m => WrapRun(m.Value, open)));
                int end = text.IndexOf(Pdi, start + open.Length, StringComparison.Ordinal);
                if (end < 0)
                {
                    // Unterminated isolate: leave the remainder as authored.
                    result.Append(text.Substring(start));
                    break;
                }
                result.Append(text.Substring(start, end + Pdi.Length - start));
                pos = end + Pdi.Length;
            }
            return result.ToString();
        }

        private static string WrapRun(string value, string open)
        {
            // "(GPT-4o)" in Persian text: the run regex grabs "GPT-4o)"
            // but not the opening paren; isolating the lone ")" scrambles
            // the pair, so an unmatched trailing paren stays outside.
            string suffix = "";
            while (value.Length > 1 && value[value.Length - 1] == ')' &&
                   value.IndexOf('(') < 0)
            {
                value = value.Substring(0, value.Length - 1);
                suffix += ")";
            }
            return open + value + Pdi + suffix;
        }
    }
}
