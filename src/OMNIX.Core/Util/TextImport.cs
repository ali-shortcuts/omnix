using System;
using System.Globalization;
using System.Text;

namespace OMNIX.Core.Util
{
    /// <summary>
    /// Decoding for text files the user hands OMNIX (chat .txt import,
    /// recipes/knowledge-pack JSON, user skill packs). Windows editors
    /// produce more shapes than plain UTF-8: UTF-8 with BOM (older
    /// Notepad), UTF-16 LE/BE with BOM (Notepad "Unicode", Excel's
    /// Unicode-text export), UTF-32, and legacy ANSI — which on a
    /// Persian/Arabic Windows install is windows-1256. The old readers
    /// each handled a different subset: strict UTF-8 rejected ANSI
    /// Persian outright, default UTF-8 turned it into U+FFFD mojibake
    /// silently, and a raw UTF8.GetString kept the BOM as U+FEFF,
    /// which Newtonsoft then refused as JSON. One decoder, used by
    /// every import path, so the shapes cannot drift apart again.
    /// Pure logic, no IO: callers own the byte cap.
    /// </summary>
    public static class TextFileDecoder
    {
        /// <summary>Decodes file bytes, or returns null when the bytes
        /// are not plausibly text (NUL/control-heavy binary, truncated
        /// UTF-16/32, invalid sequences in a BOM-declared encoding).</summary>
        public static string Decode(byte[] bytes)
        {
            if (bytes == null) return null;
            if (bytes.Length == 0) return string.Empty;
            string text;
            try
            {
                // UTF-32 first: its LE BOM starts with the UTF-16 LE BOM.
                if (StartsWith(bytes, 0x00, 0x00, 0xFE, 0xFF))
                    text = new UTF32Encoding(true, false, true)
                        .GetString(bytes, 4, bytes.Length - 4);
                else if (StartsWith(bytes, 0xFF, 0xFE, 0x00, 0x00))
                    text = new UTF32Encoding(false, false, true)
                        .GetString(bytes, 4, bytes.Length - 4);
                else if (StartsWith(bytes, 0xEF, 0xBB, 0xBF))
                    text = new UTF8Encoding(false, true)
                        .GetString(bytes, 3, bytes.Length - 3);
                else if (StartsWith(bytes, 0xFE, 0xFF))
                    text = new UnicodeEncoding(true, false, true)
                        .GetString(bytes, 2, bytes.Length - 2);
                else if (StartsWith(bytes, 0xFF, 0xFE))
                    text = new UnicodeEncoding(false, false, true)
                        .GetString(bytes, 2, bytes.Length - 2);
                else if (LooksLikeUtf16WithoutBom(bytes, true))
                    text = new UnicodeEncoding(false, false, true)
                        .GetString(bytes);
                else if (LooksLikeUtf16WithoutBom(bytes, false))
                    text = new UnicodeEncoding(true, false, true)
                        .GetString(bytes);
                else
                {
                    try
                    {
                        text = new UTF8Encoding(false, true).GetString(bytes);
                    }
                    catch (DecoderFallbackException)
                    {
                        // Not UTF-8: legacy ANSI. For this product's
                        // fa/en users that is windows-1256; decoding it
                        // as anything else is the mojibake being fixed.
                        text = DecodeWindows1256(bytes);
                        if (text == null) return null;
                    }
                }
            }
            catch (DecoderFallbackException) { return null; }
            catch (ArgumentException) { return null; }
            text = StripBom(text);
            // A NUL in decoded text means binary, whatever the BOM said.
            if (text.IndexOf('\0') >= 0) return null;
            return text;
        }

        /// <summary>Removes leading U+FEFF marks (a BOM that survived a
        /// string round-trip, e.g. Encoding.UTF8.GetString on fetched
        /// bytes). JSON parsers reject it; skill frontmatter too.</summary>
        public static string StripBom(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            int i = 0;
            while (i < text.Length && text[i] == '\uFEFF') i++;
            return i == 0 ? text : text.Substring(i);
        }

        private static bool StartsWith(byte[] bytes, params byte[] prefix)
        {
            if (bytes.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (bytes[i] != prefix[i]) return false;
            return true;
        }

        // UTF-16 saved without a BOM (some exporters): ASCII-heavy text
        // has NULs on one byte parity only. Require a strong signal so
        // binary/ANSI data is never reinterpreted.
        private static bool LooksLikeUtf16WithoutBom(byte[] bytes, bool littleEndian)
        {
            if (bytes.Length < 8 || bytes.Length % 2 != 0) return false;
            int pairs = bytes.Length / 2;
            int nulHigh = 0, nulLow = 0;
            for (int i = 0; i < pairs; i++)
            {
                if (bytes[i * 2] == 0) nulLow++;
                if (bytes[i * 2 + 1] == 0) nulHigh++;
            }
            int expected = littleEndian ? nulHigh : nulLow;
            int other = littleEndian ? nulLow : nulHigh;
            return expected > pairs / 3 && other == 0;
        }

        // windows-1256 high half (0x80..0xFF). Hand-mapped instead of
        // Encoding.GetEncoding(1256) so the result is identical on
        // .NET Framework (ships the code page) and the net8 test build
        // (does not, without a provider package).
        private static readonly char[] Windows1256High =
        {
            '\u20AC', '\u067E', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
            '\u02C6', '\u2030', '\u0679', '\u2039', '\u0152', '\u0686', '\u0698', '\u0688',
            '\u06AF', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
            '\u06A9', '\u2122', '\u0691', '\u203A', '\u0153', '\u200C', '\u200D', '\u06BA',
            '\u00A0', '\u060C', '\u00A2', '\u00A3', '\u00A4', '\u00A5', '\u00A6', '\u00A7',
            '\u00A8', '\u00A9', '\u06BE', '\u00AB', '\u00AC', '\u00AD', '\u00AE', '\u00AF',
            '\u00B0', '\u00B1', '\u00B2', '\u00B3', '\u00B4', '\u00B5', '\u00B6', '\u00B7',
            '\u00B8', '\u00B9', '\u061B', '\u00BB', '\u00BC', '\u00BD', '\u00BE', '\u061F',
            '\u06C1', '\u0621', '\u0622', '\u0623', '\u0624', '\u0625', '\u0626', '\u0627',
            '\u0628', '\u0629', '\u062A', '\u062B', '\u062C', '\u062D', '\u062E', '\u062F',
            '\u0630', '\u0631', '\u0632', '\u0633', '\u0634', '\u0635', '\u0636', '\u00D7',
            '\u0637', '\u0638', '\u0639', '\u063A', '\u0640', '\u0641', '\u0642', '\u0643',
            '\u00E0', '\u0644', '\u00E2', '\u0645', '\u0646', '\u0647', '\u0648', '\u00E7',
            '\u00E8', '\u00E9', '\u00EA', '\u00EB', '\u0649', '\u064A', '\u00EE', '\u00EF',
            '\u064B', '\u064C', '\u064D', '\u064E', '\u00F4', '\u064F', '\u0650', '\u00F7',
            '\u0651', '\u00F9', '\u0652', '\u00FB', '\u00FC', '\u200E', '\u200F', '\u06D2'
        };

        private static string DecodeWindows1256(byte[] bytes)
        {
            // Binary guard: ANSI text has no NULs and almost no C0
            // controls beyond tab/newline/form-feed.
            int controls = 0;
            foreach (byte b in bytes)
            {
                if (b == 0) return null;
                if ((b < 0x20 && b != '\t' && b != '\r' && b != '\n' && b != '\f')
                    || b == 0x7F)
                    controls++;
            }
            if (controls > Math.Max(2, bytes.Length / 50)) return null;
            var chars = new char[bytes.Length];
            for (int i = 0; i < bytes.Length; i++)
                chars[i] = bytes[i] < 0x80
                    ? (char)bytes[i]
                    : Windows1256High[bytes[i] - 0x80];
            return new string(chars);
        }
    }

    /// <summary>
    /// Numbers as Persian/Arabic users and weak models actually write
    /// them in tool arguments: Persian (۰-۹) and Arabic-Indic (٠-٩)
    /// digits, Arabic decimal separator ٫ (U+066B), thousands
    /// separator ٬ (U+066C) or comma/space grouping, fullwidth digits.
    /// Invariant parsers rejected every one of these, so a capability
    /// call with row "۵" failed instead of running.
    /// </summary>
    public static class LocalizedNumber
    {
        /// <summary>Invariant-form number text, or null when the input
        /// is not a well-formed number. Separator rules (Afghan money
        /// first): a comma grouping thousands ("12,500" = 12500, never
        /// 12.5) wins over decimal-comma whenever the shape can group;
        /// "5,5" / "0,500" / "1234,500" stay decimal comma because
        /// they cannot group. When both separators appear the last
        /// one is the decimal separator ("1,000.5" and "1.000,5" are
        /// both 1000.5). Repeated single-separator groups of three
        /// are thousands ("1.000.000"); anything malformed ("--5",
        /// "5.5.5", "e5", "5e", "-") is null, never a guess.</summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            // Grouping chars (space/_/٬) were stripped anywhere, so
            // "1 2" guessed 12, "- 5" guessed -5 and "_5" guessed 5.
            // A grouping separator is only legal between digit
            // groups of thousands shape (1-3 digits, then 3s).
            if (!ValidGrouping(text.Trim())) return null;
            var sb = new StringBuilder(text.Length);
            foreach (char raw in text.Trim())
            {
                char c = raw;
                if (c >= '\u06F0' && c <= '\u06F9') c = (char)('0' + (c - '\u06F0'));
                else if (c >= '\u0660' && c <= '\u0669') c = (char)('0' + (c - '\u0660'));
                else if (c >= '\uFF10' && c <= '\uFF19') c = (char)('0' + (c - '\uFF10'));
                else if (c == '\u066B' || c == '\uFF0E') c = '.';   // ٫ ． decimal
                else if (c == '\u060C' || c == '\uFF0C') c = ',';   // ، ， comma
                else if (c == '\u2212' || c == '\uFF0D') c = '-';   // − － minus
                else if (c == '\uFF0B') c = '+';                     // ＋
                else if (c == '\u066C' || c == ' ' || c == '\u00A0' ||
                         c == '\u202F' || c == '\u200C' || c == '_')
                    continue;                                  // ٬ / grouping
                if ((c >= '0' && c <= '9') || c == '.' || c == ',' ||
                    c == '-' || c == '+' || c == 'e' || c == 'E')
                    sb.Append(c);
                else return null;
            }
            string s = sb.ToString();
            // Split exponent: at most one e, digits after optional sign.
            string mantissa = s, exponent = null;
            int eIndex = s.IndexOf('e');
            int eUpper = s.IndexOf('E');
            if (eIndex >= 0 && eUpper >= 0) return null;
            if (eIndex < 0) eIndex = eUpper;
            if (eIndex >= 0)
            {
                mantissa = s.Substring(0, eIndex);
                exponent = s.Substring(eIndex + 1);
                string expDigits = exponent;
                if (expDigits.StartsWith("+") || expDigits.StartsWith("-"))
                    expDigits = expDigits.Substring(1);
                if (expDigits.Length == 0 || !AllDigits(expDigits)) return null;
            }
            string sign = "";
            if (mantissa.StartsWith("+") || mantissa.StartsWith("-"))
            {
                sign = mantissa.Substring(0, 1);
                mantissa = mantissa.Substring(1);
            }
            if (mantissa.Length == 0) return null;
            foreach (char c in mantissa)
                if (!((c >= '0' && c <= '9') || c == '.' || c == ','))
                    return null;
            string body = NormalizeSeparators(mantissa);
            if (body == null) return null;
            return sign + body + (exponent == null ? "" : "e" + exponent);
        }

        private static bool IsGroupingChar(char c)
        {
            return c == '\u066C' || c == ' ' || c == '\u00A0' ||
                   c == '\u202F' || c == '\u200C' || c == '_';
        }

        private static bool IsDigitLike(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= '\u06F0' && c <= '\u06F9') ||
                   (c >= '\u0660' && c <= '\u0669') ||
                   (c >= '\uFF10' && c <= '\uFF19');
        }

        private static bool ValidGrouping(string text)
        {
            bool any = false;
            foreach (char c in text) if (IsGroupingChar(c)) any = true;
            if (!any) return true;
            var segments = new System.Collections.Generic.List<string>();
            var current = new StringBuilder();
            foreach (char c in text)
            {
                if (IsGroupingChar(c))
                {
                    segments.Add(current.ToString());
                    current.Length = 0;
                }
                else current.Append(c);
            }
            segments.Add(current.ToString());
            for (int i = 0; i < segments.Count; i++)
            {
                string seg = segments[i];
                if (i == 0 && seg.Length > 0 &&
                    (seg[0] == '-' || seg[0] == '+' ||
                     seg[0] == '\u2212' || seg[0] == '\uFF0D' ||
                     seg[0] == '\uFF0B'))
                    seg = seg.Substring(1);
                // Last segment may carry decimal/exponent tail.
                if (i == segments.Count - 1)
                {
                    int cut = seg.Length;
                    for (int j = 0; j < seg.Length; j++)
                        if (!IsDigitLike(seg[j])) { cut = j; break; }
                    seg = seg.Substring(0, cut);
                }
                if (seg.Length == 0) return false;
                foreach (char c in seg)
                    if (!IsDigitLike(c)) return false;
                if (i == 0)
                {
                    if (seg.Length > 3) return false;
                }
                else if (seg.Length != 3) return false;
            }
            return true;
        }

        private static bool AllDigits(string s)
        {
            foreach (char c in s)
                if (c < '0' || c > '9') return false;
            return s.Length > 0;
        }

        // Mantissa of digits/./, only; returns invariant form or null.
        private static string NormalizeSeparators(string m)
        {
            bool anyDigit = false;
            foreach (char c in m) if (c >= '0' && c <= '9') anyDigit = true;
            if (!anyDigit) return null;
            int dots = CountOf(m, '.'), commas = CountOf(m, ',');
            if (dots > 0 && commas > 0)
            {
                // Last separator is decimal, the other groups thousands.
                char decimalSep = m.LastIndexOf('.') > m.LastIndexOf(',')
                    ? '.' : ',';
                char groupSep = decimalSep == '.' ? ',' : '.';
                if (CountOf(m, decimalSep) != 1) return null;
                // Validate group shapes: "1,.5" and "1,2.3" guessed
                // 1.5/12.3 by stripping the grouping separator.
                int at = m.IndexOf(decimalSep);
                string intPart = m.Substring(0, at);
                string fracPart = m.Substring(at + 1);
                if (intPart.Length == 0 || !AllDigits(fracPart))
                    return null;
                string[] groups = intPart.Split(groupSep);
                if (groups[0].Length == 0 || groups[0].Length > 3 ||
                    !AllDigits(groups[0])) return null;
                for (int i = 1; i < groups.Length; i++)
                    if (groups[i].Length != 3 || !AllDigits(groups[i]))
                        return null;
                return string.Join("", groups) + "." + fracPart;
            }
            if (commas == 1)
            {
                int at = m.IndexOf(',');
                string head = m.Substring(0, at), tail = m.Substring(at + 1);
                if (head.Length == 0 || tail.Length == 0) return null;
                // "12,500" groups; "0,500" and "1234,500" cannot.
                bool groups = tail.Length == 3 && head.Length >= 1 &&
                    head.Length <= 3 && head[0] != '0';
                return groups ? head + tail : head + "." + tail;
            }
            if (commas > 1) return GroupedOrDecimal(m, ',');
            if (dots > 1) return GroupedOrDecimal(m, '.');
            return m; // zero or one dot: invariant already
        }

        // Repeated separator: all-3-digit tail groups = thousands
        // ("1.000.000"); a short final group after 3-digit groups is
        // the decimal part ("1,000,50"); anything else is malformed.
        private static string GroupedOrDecimal(string m, char sep)
        {
            string[] groups = m.Split(sep);
            if (groups[0].Length == 0 || groups[0].Length > 3) return null;
            bool allThree = true;
            for (int i = 1; i < groups.Length; i++)
                if (groups[i].Length != 3) allThree = false;
            if (allThree) return string.Join("", groups);
            for (int i = 1; i < groups.Length - 1; i++)
                if (groups[i].Length != 3) return null;
            string last = groups[groups.Length - 1];
            if (last.Length == 0 || last.Length > 2) return null;
            var head = new string[groups.Length - 1];
            Array.Copy(groups, head, head.Length);
            return string.Join("", head) + "." + last;
        }

        private static int CountOf(string s, char c)
        {
            int n = 0;
            foreach (char ch in s) if (ch == c) n++;
            return n;
        }

        public static bool TryParseInteger(string text, out int value)
        {
            value = 0;
            string s = Normalize(text);
            if (s == null) return false;
            if (int.TryParse(s, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out value))
                return true;
            // "5.0" / "۵٫۰": a model that emits floats for counts.
            double d;
            if (double.TryParse(s, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out d) &&
                !double.IsNaN(d) && !double.IsInfinity(d) &&
                d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue)
            {
                value = (int)d;
                return true;
            }
            return false;
        }

        public static bool TryParseDouble(string text, out double value)
        {
            value = 0;
            string s = Normalize(text);
            if (s == null) return false;
            return double.TryParse(s, NumberStyles.Float,
                       CultureInfo.InvariantCulture, out value) &&
                   !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
