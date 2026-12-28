using System;

namespace OMNIX.Core.Theming
{
    /// <summary>
    /// Pure parsing of one Windows Personalize light-theme registry
    /// value (AppsUseLightTheme / SystemUsesLightTheme), split out
    /// of ThemeManager (WPF) so every shape policy tooling writes
    /// is unit-tested on Linux. True when the value parsed, with
    /// dark = the value says "not light". An unparsable shape
    /// returns false so the caller falls through to the secondary
    /// value instead of pinning System mode to light.
    /// </summary>
    public static class ThemeRegistryValue
    {
        public static bool TryReadLightTheme(object v, out bool dark)
        {
            dark = false;
            if (v == null) return false;
            if (v is bool) { dark = !(bool)v; return true; }
            if (v is char)
            {
                char ch = (char)v;
                // Localized digits, same ranges the string
                // form maps below: a Persian-digit char read
                // as unparsable and pinned the fallback.
                if (ch >= '\uFF10' && ch <= '\uFF19')
                    ch = (char)('0' + (ch - '\uFF10'));
                else if (ch >= '\u0660' && ch <= '\u0669')
                    ch = (char)('0' + (ch - '\u0660'));
                else if (ch >= '\u06F0' && ch <= '\u06F9')
                    ch = (char)('0' + (ch - '\u06F0'));
                if (ch < '0' || ch > '9') return false;
                dark = ch == '0';
                return true;
            }
            if (v is int) { dark = ((int)v) == 0; return true; }
            if (v is long) { dark = ((long)v) == 0; return true; }
            if (v is uint) { dark = ((uint)v) == 0; return true; }
            if (v is ulong) { dark = ((ulong)v) == 0; return true; }
            if (v is short) { dark = ((short)v) == 0; return true; }
            if (v is ushort) { dark = ((ushort)v) == 0; return true; }
            if (v is byte) { dark = ((byte)v) == 0; return true; }
            if (v is sbyte) { dark = ((sbyte)v) == 0; return true; }
            // JSON policy numbers arrive as double/float/decimal.
            if (v is double)
            {
                double d = (double)v;
                if (double.IsNaN(d) || double.IsInfinity(d))
                    return false;
                dark = d == 0;
                return true;
            }
            if (v is float)
            {
                float f = (float)v;
                if (float.IsNaN(f) || float.IsInfinity(f))
                    return false;
                dark = f == 0;
                return true;
            }
            if (v is decimal) { dark = ((decimal)v) == 0; return true; }

            // REG_BINARY: little-endian integer bytes policy
            // tooling writes instead of a DWORD. Any nonzero byte
            // is a nonzero (light) value; empty is unparsable.
            byte[] bytes = v as byte[];
            if (bytes != null)
            {
                if (bytes.Length == 0) return false;
                dark = true;
                foreach (byte b in bytes)
                    if (b != 0) dark = false;
                return true;
            }

            // REG_MULTI_SZ: the first entry that parses carries
            // it; a garbage first entry must not hide a valid
            // second one (nor pin the caller to the fallback).
            string[] multi = v as string[];
            if (multi != null)
            {
                foreach (string entry in multi)
                    if (!string.IsNullOrWhiteSpace(entry) &&
                        TryReadLightTheme(entry, out dark))
                        return true;
                return false;
            }

            string text = v as string;
            if (text == null) return false;
            // A raw REG_SZ can keep its NUL terminator.
            text = text.Trim().TrimEnd('\0').Trim();
            // Localized digits (fullwidth, Arabic-Indic, Persian)
            // in a policy string are still the number.
            var mapped = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= '\uFF10' && c <= '\uFF19')
                    mapped.Append((char)('0' + (c - '\uFF10')));
                else if (c >= '\u0660' && c <= '\u0669')
                    mapped.Append((char)('0' + (c - '\u0660')));
                else if (c >= '\u06F0' && c <= '\u06F9')
                    mapped.Append((char)('0' + (c - '\u06F0')));
                else mapped.Append(c);
            }
            text = mapped.ToString();
            // Quoted numeric string from policy export ("\"0\"").
            while (text.Length >= 2 &&
                   ((text[0] == '"' &&
                     text[text.Length - 1] == '"') ||
                    (text[0] == '\'' &&
                     text[text.Length - 1] == '\'')))
                text = text.Substring(1, text.Length - 2).Trim();
            // Word forms with any separator ("light mode",
            // "dark_mode", "DarkMode"): policy exports vary
            // the joiner, the word is the same.
            string wordKey = text.Replace(" ", "")
                .Replace("_", "").Replace("-", "")
                .Replace("\u200C", "")
                // Tab/dot/slash joiners read as the same word
                // form ("dark\tmode", "dark.mode") but fell
                // through unparsable, pinning the fallback.
                .Replace("\t", "").Replace(".", "")
                .Replace("/", "").Replace("\\", "")
                .Replace("\u00A0", "").Replace("\u200D", "");
            if (string.Equals(wordKey, "lightmode",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "true",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "yes",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "on",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "enabled",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "light",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "light-mode",
                    StringComparison.OrdinalIgnoreCase) ||
                text == "\u0631\u0648\u0634\u0646")
            {
                dark = false;
                return true;
            }
            if (string.Equals(wordKey, "darkmode",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "false",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "no",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "off",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "disabled",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "dark",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "dark-mode",
                    StringComparison.OrdinalIgnoreCase) ||
                text == "\u062A\u0627\u0631\u06CC\u06A9")
            {
                dark = true;
                return true;
            }
            // .reg binary export: "hex:00,00,00,00" (and the
            // typed "hex(7):..." form): any nonzero byte is a
            // nonzero (light) value, all-zero is dark.
            if (text.StartsWith("hex:",
                    StringComparison.OrdinalIgnoreCase) ||
                (text.StartsWith("hex(",
                     StringComparison.OrdinalIgnoreCase) &&
                 text.IndexOf("):", StringComparison.Ordinal) > 4))
            {
                int colon = text.IndexOf(':');
                string body = text.Substring(colon + 1)
                    .Replace("\\", "").Replace(" ", "");
                if (body.Length == 0) return false;
                bool anyNonZero = false;
                bool sawByte = false;
                foreach (string token in body.Split(','))
                {
                    if (token.Length == 0) continue;
                    long b;
                    if (!long.TryParse(token,
                            System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo
                                .InvariantCulture, out b) ||
                        b < 0 || b > 255)
                        return false;
                    sawByte = true;
                    if (b != 0) anyNonZero = true;
                }
                // Only empty tokens ("hex:,,") is unparsable,
                // not dark: pinning System mode to dark hid
                // the secondary registry value.
                if (!sawByte) return false;
                dark = !anyNonZero;
                return true;
            }
            // .reg export shape: "dword:00000000" (hex).
            if (text.StartsWith("dword:",
                    StringComparison.OrdinalIgnoreCase))
            {
                long dword;
                if (long.TryParse(text.Substring(6),
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out dword))
                {
                    dark = dword == 0;
                    return true;
                }
                // Beyond long range the value is still a
                // number: any nonzero hex digit is light,
                // all-zero is dark. Overflow read as
                // unparsable pinned System mode to fallback.
                return TryReadHugeHex(text.Substring(6), out dark);
            }
            long parsed;
            if (long.TryParse(text, out parsed))
            {
                dark = parsed == 0;
                return true;
            }
            // Decimal string from JSON policy export ("0.0",
            // "1.00"): integral only, a real fraction is not a
            // light-theme flag.
            decimal dec;
            if (decimal.TryParse(text,
                    System.Globalization.NumberStyles
                        .AllowLeadingSign |
                    System.Globalization.NumberStyles
                        .AllowDecimalPoint,
                    System.Globalization.CultureInfo
                        .InvariantCulture, out dec) &&
                dec == decimal.Truncate(dec))
            {
                dark = dec == 0;
                return true;
            }
            // Scientific form ("0e5", "1e0") and integers
            // beyond long/decimal range: integral only, a
            // real fraction is not a light-theme flag. The
            // digit scan covers magnitudes double itself
            // overflows ("1e999", a 400-digit integer).
            double dbl;
            if (double.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out dbl) &&
                !double.IsNaN(dbl) && !double.IsInfinity(dbl) &&
                dbl == Math.Truncate(dbl))
            {
                dark = dbl == 0;
                return true;
            }
            if (TryReadHugeDecimal(text, out dark)) return true;
            // Binary/octal/hex string ("0b1", "0o1", "0x1", and
            // signed "-0x1" / "+0b1") from policy exports: the
            // settings parser accepts these shapes, and an
            // unparsed one pinned System mode to the fallback.
            string radixText = text;
            if (radixText.Length > 0 &&
                (radixText[0] == '+' || radixText[0] == '-'))
                radixText = radixText.Substring(1);
            if (radixText.Length > 2 &&
                (radixText.StartsWith("0b",
                     StringComparison.OrdinalIgnoreCase) ||
                 radixText.StartsWith("0o",
                     StringComparison.OrdinalIgnoreCase)))
            {
                int radix = radixText[1] == 'b' ||
                    radixText[1] == 'B' ? 2 : 8;
                bool anyNonZeroDigit = false;
                foreach (char c in radixText.Substring(2))
                {
                    int digit = c - '0';
                    if (digit < 0 || digit >= radix) return false;
                    if (digit != 0) anyNonZeroDigit = true;
                }
                dark = !anyNonZeroDigit;
                return true;
            }
            if (radixText.Length > 2 &&
                radixText.StartsWith("0x",
                    StringComparison.OrdinalIgnoreCase))
            {
                long hex;
                if (long.TryParse(radixText.Substring(2),
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out hex))
                {
                    dark = hex == 0;
                    return true;
                }
                return TryReadHugeHex(radixText.Substring(2),
                    out dark);
            }
            return false;
        }

        // Hex digit string of any length: dark iff every
        // digit is zero. False when not hex digits at all.
        private static bool TryReadHugeHex(string text, out bool dark)
        {
            dark = false;
            if (string.IsNullOrEmpty(text)) return false;
            bool anyNonZero = false;
            foreach (char c in text)
            {
                bool hexDigit = (c >= '0' && c <= '9') ||
                    (c >= 'a' && c <= 'f') ||
                    (c >= 'A' && c <= 'F');
                if (!hexDigit) return false;
                if (c != '0') anyNonZero = true;
            }
            dark = !anyNonZero;
            return true;
        }

        // Decimal/scientific magnitude beyond double range:
        // a nonzero mantissa with a huge positive exponent
        // (or a huge integer) is a nonzero (light) value; an
        // all-zero mantissa is dark. Finite non-integral
        // forms ("5e-1", "0.5") already failed the integral
        // checks above and stay unparsable here.
        private static bool TryReadHugeDecimal(string text,
            out bool dark)
        {
            dark = false;
            if (string.IsNullOrEmpty(text)) return false;
            int i = 0;
            if (text[i] == '+' || text[i] == '-') i++;
            bool anyDigit = false;
            bool anyNonZero = false;
            bool fractionNonZero = false;
            bool seenDot = false;
            int digitCount = 0;
            int fractionDigits = 0;
            int lastNonZeroDigit = -1;
            for (; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '0' && c <= '9')
                {
                    anyDigit = true;
                    if (seenDot) fractionDigits++;
                    if (c != '0')
                    {
                        anyNonZero = true;
                        lastNonZeroDigit = digitCount;
                        if (seenDot) fractionNonZero = true;
                    }
                    digitCount++;
                }
                else if (c == '.' && !seenDot) seenDot = true;
                else if (c == 'e' || c == 'E') break;
                else return false;
            }
            if (!anyDigit) return false;
            if (i >= text.Length)
            {
                // Pure integer/decimal: only magnitudes the
                // parsers above could not hold reach here.
                if (fractionNonZero) return false;
                dark = !anyNonZero;
                return true;
            }
            i++;
            bool expNegative = false;
            if (i < text.Length &&
                (text[i] == '+' || text[i] == '-'))
            {
                expNegative = text[i] == '-';
                i++;
            }
            bool anyExpDigit = false;
            long exponent = 0;
            for (; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9') return false;
                anyExpDigit = true;
                if (exponent < 100000)
                    exponent = exponent * 10 + (text[i] - '0');
            }
            if (!anyExpDigit) return false;
            if (!anyNonZero) { dark = true; return true; }
            // Integral iff the decimal shift leaves no
            // nonzero digit right of the point. The old gate
            // (positive exponent > 308 only) rejected a
            // 400-digit mantissa with e1 -- the same value
            // without the exponent parsed -- and every
            // integral negative-exponent form ("100e-2").
            long shift = (expNegative ? -exponent : exponent) -
                fractionDigits;
            if (shift >= 0) { dark = false; return true; }
            long trailingZeros =
                digitCount - 1 - lastNonZeroDigit;
            if (trailingZeros >= -shift)
            {
                dark = false;
                return true;
            }
            return false;
        }
    }
}
