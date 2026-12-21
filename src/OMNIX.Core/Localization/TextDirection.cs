using System;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Localization
{
    /// <summary>
    /// Pure fa/en direction detection (no WPF), shared by the Markdown
    /// renderer, the chat input and the write-preview dialogs so every
    /// surface decides RTL/LTR the same way and the logic is unit-tested
    /// on Linux. Only STRONG letters count: Persian/Arabic digits and
    /// punctuation (U+06F0-06F9, U+060C, U+061F...) are weak/neutral in
    /// the bidi algorithm, so a draft starting with "۱۲۳" or "؟" must not
    /// flip the box by itself, and fenced/inline code, URLs and e-mail
    /// addresses (always LTR islands) must not outvote the prose around
    /// them — a Persian answer opening with a big English code block is
    /// still a Persian answer.
    /// </summary>
    public static class TextDirection
    {
        private static readonly Regex FencedCode = new Regex(
            "```.*?```", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex InlineCode = new Regex(
            "`[^`]*`", RegexOptions.Compiled);
        private static readonly Regex UrlOrEmail = new Regex(
            @"(https?://|www\.)\S+|\S+@\S+\.\S+", RegexOptions.Compiled);

        /// <summary>True for a strong RTL letter (Persian/Arabic script,
        /// excluding digits, punctuation and combining marks).</summary>
        public static bool IsStrongRtl(char c)
        {
            return (c >= '\u0591' && c <= '\u05F2') ||   // Hebrew
                   (c >= '\u0621' && c <= '\u064A') ||   // Arabic letters
                   (c >= '\u066E' && c <= '\u06D3') ||   // incl. Persian پ چ گ ژ
                   (c >= '\u06FA' && c <= '\u06FC') ||
                   c == '\u06FF' ||
                   (c >= '\uFB1D' && c <= '\uFB4F') ||   // Hebrew presentation
                   (c >= '\uFB50' && c <= '\uFBC1') ||   // presentation forms
                   (c >= '\uFBD3' && c <= '\uFD3F') ||
                   (c >= '\uFE70' && c <= '\uFEFC');
        }

        /// <summary>True for a strong LTR letter (Latin incl. extended).</summary>
        public static bool IsStrongLtr(char c)
        {
            // Not Latin-only: a Russian/Greek/Chinese answer in a
            // Persian UI previously had NO strong LTR letters, so it
            // fell back to the UI direction and rendered RTL.
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                   (c >= '\u00C0' && c <= '\u024F' && c != '\u00D7' && c != '\u00F7') ||
                   (c >= '\u0370' && c <= '\u03FF') ||   // Greek
                   (c >= '\u0400' && c <= '\u04FF') ||   // Cyrillic
                   (c >= '\u0530' && c <= '\u058F') ||   // Armenian
                   (c >= '\u10A0' && c <= '\u10FF') ||   // Georgian
                   (c >= '\u0900' && c <= '\u097F') ||   // Devanagari
                   (c >= '\u4E00' && c <= '\u9FFF') ||   // CJK
                   (c >= '\u3040' && c <= '\u30FF') ||   // Hiragana/Katakana
                   (c >= '\uAC00' && c <= '\uD7AF');     // Hangul
        }

        /// <summary>
        /// Direction of the first strong letter, or null when the text
        /// has none yet (empty / digits / punctuation only) so callers
        /// can keep inheriting the UI language instead of guessing.
        /// </summary>
        public static bool? FirstStrongIsRtl(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            for (int i = 0; i < text.Length; i++)
            {
                if (IsStrongRtl(text[i])) return true;
                if (IsStrongLtr(text[i])) return false;
            }
            return null;
        }

        /// <summary>
        /// Majority direction of the prose (code/URLs excluded). Ties and
        /// no-strong-letter text fall back to the first strong letter,
        /// then to <paramref name="fallbackRtl"/> (the UI language).
        /// </summary>
        public static bool IsRtl(string text, bool fallbackRtl)
        {
            if (string.IsNullOrEmpty(text)) return fallbackRtl;
            string prose = UrlOrEmail.Replace(
                InlineCode.Replace(FencedCode.Replace(text, " "), " "), " ");
            int rtl = 0, ltr = 0;
            int limit = Math.Min(prose.Length, 2000);
            for (int i = 0; i < limit; i++)
            {
                if (IsStrongRtl(prose[i])) rtl++;
                else if (IsStrongLtr(prose[i])) ltr++;
            }
            if (rtl != ltr) return rtl > ltr;
            bool? first = FirstStrongIsRtl(prose);
            return first.HasValue ? first.Value : fallbackRtl;
        }
    }
}
