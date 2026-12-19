using System;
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

        // Latin/digit runs incl. inner separators: "GPT-4o", "16.0.17928", "C:\Users\a", "=SUM(A1:A5)"
        private static readonly Regex LtrRun = new Regex(
            @"[A-Za-z0-9][A-Za-z0-9\-_\./\\:=+*()]*[A-Za-z0-9\)]|[A-Za-z0-9]",
            RegexOptions.Compiled);
        private static readonly Regex RtlRun = new Regex(
            @"[\u0600-\u06FF][\u0600-\u06FF\s]*[\u0600-\u06FF]|[\u0600-\u06FF]",
            RegexOptions.Compiled);

        /// <summary>Wrap LTR runs for safe embedding in Persian (RTL) text.</summary>
        public static string IsolateLtr(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (text.IndexOf(Lri, StringComparison.Ordinal) >= 0) return text; // already isolated
            return LtrRun.Replace(text, m => Lri + m.Value + Pdi);
        }

        /// <summary>Wrap Persian runs for safe embedding in English (LTR) text.</summary>
        public static string IsolateRtl(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (text.IndexOf(Rli, StringComparison.Ordinal) >= 0) return text;
            return RtlRun.Replace(text, m => Rli + m.Value + Pdi);
        }

        /// <summary>Isolate the foreign-direction runs for the selected UI language.</summary>
        public static string ForUi(string text, bool persianUi)
        {
            return persianUi ? IsolateLtr(text) : IsolateRtl(text);
        }
    }
}
