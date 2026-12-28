using System;
using System.Globalization;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Pure parsing/normalisation for the Settings page's numeric and
    /// execution-delay fields (no WPF, unit-tested on Linux). The page
    /// previously used int.TryParse directly: Persian digits typed in a
    /// Persian UI ("۵۰۰") failed the parse and silently reset the limit
    /// to the default, huge values were accepted unbounded, and saving
    /// Settings rewrote the chat speed picker's Instant (1 ms) to the
    /// slider minimum (100 ms) because the slider cannot represent it.
    /// </summary>
    public static class SettingsInput
    {
        public const int MinHistoryMessages = 10;
        public const int MaxHistoryMessages = 5000;
        public const int MinHistoryDays = 1;
        public const int MaxHistoryDays = 3650;
        public const string DefaultBusinessLocale =
            "Afghanistan; Dari; currency AFN";

        /// <summary>History limit from a text box: fa/ar digits accepted,
        /// blank/garbage keeps the fallback, result clamped to [min,max]
        /// so a typed 100000000 cannot make history retention unbounded.</summary>
        public static int ParseHistoryLimit(string text, int fallback,
            int min, int max)
        {
            int value;
            if (!TryParseLocalizedInt(text, out value))
                value = fallback;
            if (value < min) value = min;
            if (value > max) value = max;
            return value;
        }

        // Last BMP numeral glyphs (ui0507d27;
        // corpus 0x): Bengali currency, Oriya/
        // Malayalam/North Indic fractions, Telugu
        // fraction digits, Tibetan half digits,
        // Khmer lek attak, New Tai Lue tham,
        // dingbat circled, Coptic fraction,
        // ideographic annotation/parenthesized/
        // circled, Runic, ideographic zero,
        // Hangzhou and Bamum (140 No/Nl) survive
        // FormKC, so they reset the limit like
        // garbage before. Append each glyph
        // value like the trainer fold;
        // after this no No/Nl remains unfolded.
        private static string BmpNumeralGlyph(char c)
        {
            if (c >= '\u09F4' && c <= '\u09F9')
                return new[] { "1\u204416", "1\u20448", "3\u204416", "1\u20444", "3\u20444", "16" }[c - '\u09F4'];
            if (c >= '\u0B72' && c <= '\u0B77')
                return new[] { "1\u20444", "1\u20442", "3\u20444", "1\u204416", "1\u20448", "3\u204416" }[c - '\u0B72'];
            if (c >= '\u0C78' && c <= '\u0C7E')
                return new[] { "0", "1", "2", "3", "1", "2", "3" }[c - '\u0C78'];
            if (c >= '\u0D58' && c <= '\u0D5E')
                return new[] { "1\u2044160", "1\u204440", "3\u204480", "1\u204420", "1\u204410", "3\u204420", "1\u20445" }[c - '\u0D58'];
            if (c >= '\u0D73' && c <= '\u0D78')
                return new[] { "1\u20444", "1\u20442", "3\u20444", "1\u204416", "1\u20448", "3\u204416" }[c - '\u0D73'];
            if (c >= '\u0F2A' && c <= '\u0F33')
                return new[] { "1\u20442", "3\u20442", "5\u20442", "7\u20442", "9\u20442", "11\u20442", "13\u20442", "15\u20442", "17\u20442", "-1\u20442" }[c - '\u0F2A'];
            if (c >= '\u17F0' && c <= '\u17F9')
                return new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" }[c - '\u17F0'];
            if (c == '\u19DA') return "1";
            if (c >= '\u2776' && c <= '\u2793')
                return new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10" }[c - '\u2776'];
            if (c == '\u2CFD') return "1\u20442";
            if (c >= '\u3192' && c <= '\u3195')
                return new[] { "1", "2", "3", "4" }[c - '\u3192'];
            if (c >= '\u3220' && c <= '\u3229')
                return new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10" }[c - '\u3220'];
            if (c >= '\u3280' && c <= '\u3289')
                return new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10" }[c - '\u3280'];
            if (c >= '\uA830' && c <= '\uA835')
                return new[] { "1\u20444", "1\u20442", "3\u20444", "1\u204416", "1\u20448", "3\u204416" }[c - '\uA830'];
            if (c >= '\u16EE' && c <= '\u16F0')
                return new[] { "17", "18", "19" }[c - '\u16EE'];
            if (c == '\u3007') return "0";
            if (c >= '\u3021' && c <= '\u3029')
                return new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9" }[c - '\u3021'];
            if (c >= '\u3038' && c <= '\u303A')
                return new[] { "10", "20", "30" }[c - '\u3038'];
            if (c >= '\uA6E6' && c <= '\uA6EF')
                return new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" }[c - '\uA6E6'];
            return null;
        }

        public static bool TryParseLocalizedInt(string text, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            // A quoted pasted value ("\"500\"" from JSON/config)
            // failed the parse and reset the limit.
            while (t.Length >= 2 &&
                   ((t[0] == '"' && t[t.Length - 1] == '"') ||
                    (t[0] == '\'' && t[t.Length - 1] == '\'') ||
                    (t[0] == '\u00AB' && t[t.Length - 1] == '\u00BB') ||
                    (t[0] == '`' && t[t.Length - 1] == '`') ||
                    (t[0] == '[' && t[t.Length - 1] == ']')))
                t = t.Substring(1, t.Length - 2).Trim();
            var chars = new System.Text.StringBuilder(t.Length);
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                // Math digit blocks (𝟓𝟎𝟎 bold, 𝟧 sans, 𝟻 mono):
                // five consecutive 0-9 alphabets a pasted model
                // answer carries; unmapped they reset the limit.
                if (char.IsHighSurrogate(c) && i + 1 < t.Length &&
                    char.IsLowSurrogate(t[i + 1]))
                {
                    int cp = char.ConvertToUtf32(c, t[i + 1]);
                    if (cp >= 0x1D7CE && cp <= 0x1D7FF)
                    {
                        chars.Append((char)(
                            '0' + (cp - 0x1D7CE) % 10));
                        i++;
                        continue;
                    }
                    // Combining Grantha digits are Mn,
                    // not Nd (ui0107d27): reset the
                    // limit like garbage before.
                    if (cp >= 0x11366 && cp <= 0x1136C)
                    {
                        chars.Append((char)(
                            '0' + (cp - 0x11366)));
                        i++;
                        continue;
                    }
                    // Aegean/Greek/counting-rod
                    // numeral glyphs are No/Nl
                    // (ui0237d27): reset the limit
                    // like garbage before. Append
                    // each glyph value like the
                    // trainer fold; unit signs stay.
                    string astral = null;
                    if (cp >= 0x10107 && cp <= 0x10133)
                    {
                        int gi = cp - 0x10107;
                        int scale = 1;
                        for (int k = 0; k < gi / 9; k++)
                            scale *= 10;
                        astral = ((gi % 9 + 1) * scale)
                            .ToString();
                    }
                    else if (cp >= 0x10140 &&
                             cp <= 0x10178)
                        astral = new[] {
                            "1\u20444", "1\u20442", "1", "5", "50", "500",
                            "5000", "50000", "5", "10", "50", "100",
                            "500", "1000", "5000", "5", "10", "50",
                            "100", "500", "1000", "10000", "50000", "10",
                            "1", "1", "1", "2", "2", "2",
                            "2", "5", "10", "10", "10", "10",
                            "10", "30", "50", "50", "50", "50",
                            "100", "300", "500", "500", "500", "500",
                            "500", "1000", "5000", "5", "50", "1\u20442",
                            "1\u20442", "2\u20443", "3\u20444" }[cp - 0x10140];
                    else if (cp == 0x1018A) astral = "0";
                    else if (cp == 0x1018B)
                        astral = "1\u20444";
                    else if (cp >= 0x1D360 &&
                             cp <= 0x1D368)
                        astral = (cp - 0x1D35F)
                            .ToString();
                    else if (cp >= 0x1D369 &&
                             cp <= 0x1D371)
                        astral = ((cp - 0x1D368) * 10)
                            .ToString();
                    else if (cp >= 0x1D372 &&
                             cp <= 0x1D376)
                        astral = (cp - 0x1D371)
                            .ToString();
                    else if (cp == 0x1D377) astral = "1";
                    else if (cp == 0x1D378) astral = "5";
                    // Cuneiform/Coptic/Old Italic/
                    // Gothic/Old Persian/Kaktovik/
                    // Mayan/Mende numeral glyphs
                    // are No/Nl (ui0307d27): reset
                    // the limit like garbage
                    // before. Append each glyph
                    // value like the trainer fold;
                    // cuneiform punctuation stays.
                    else if (cp >= 0x12400 &&
                             cp <= 0x1246E)
                        astral = new[] {
                            "2", "3", "4", "5", "6", "7", "8", "9",
                            "3", "4", "5", "6", "7", "8", "9", "4",
                            "5", "6", "7", "8", "9", "1", "2", "3",
                            "4", "5", "6", "7", "8", "9", "1", "2",
                            "3", "4", "5", "2", "3", "3", "4", "5",
                            "6", "7", "8", "9", "1", "2", "3", "3",
                            "4", "5", "216000", "432000", "1", "2", "3", "3",
                            "4", "5", "3", "3", "4", "4", "4", "4",
                            "6", "7", "7", "7", "8", "8", "9", "9",
                            "9", "9", "2", "3", "4", "5", "6", "1",
                            "2", "3", "4", "4", "5", "5", "2", "3",
                            "1", "2", "1\u20443", "2\u20443", "5\u20446", "1\u20443", "2\u20443", "1\u20448",
                            "1\u20444", "1\u20446", "1\u20444", "1\u20444", "1\u20442", "1\u20443", "2\u20443", "40",
                            "50", "4", "5", "6", "7", "8", "9"
                            }[cp - 0x12400];
                    else if (cp >= 0x102E1 &&
                             cp <= 0x102FB)
                    {
                        int gi = cp - 0x102E1;
                        int scale = 1;
                        for (int k = 0; k < gi / 9; k++)
                            scale *= 10;
                        astral = ((gi % 9 + 1) * scale)
                            .ToString();
                    }
                    else if (cp >= 0x10320 &&
                             cp <= 0x10323)
                        astral = new[] { "1", "5",
                            "10", "50" }[cp - 0x10320];
                    else if (cp == 0x10341)
                        astral = "90";
                    else if (cp == 0x1034A)
                        astral = "900";
                    else if (cp >= 0x103D1 &&
                             cp <= 0x103D5)
                        astral = new[] { "1", "2",
                            "10", "20", "100"
                            }[cp - 0x103D1];
                    else if (cp >= 0x1D2C0 &&
                             cp <= 0x1D2D3)
                        astral = (cp - 0x1D2C0)
                            .ToString();
                    else if (cp >= 0x1D2E0 &&
                             cp <= 0x1D2F3)
                        astral = (cp - 0x1D2E0)
                            .ToString();
                    else if (cp >= 0x1E8C7 &&
                             cp <= 0x1E8CF)
                        astral = (cp - 0x1E8C6)
                            .ToString();
                    // Aramaic-cluster astral
                    // numeral glyphs are No
                    // (ui0337d27): reset the limit
                    // like garbage before. Append
                    // each glyph value like the
                    // trainer fold.
                    else if (cp >= 0x10858 && cp <= 0x1085F)
                        astral = new[] { "1", "2", "3", "10", "20", "100", "1000", "10000" }[cp - 0x10858];
                    else if (cp >= 0x10879 && cp <= 0x1087F)
                        astral = new[] { "1", "2", "3", "4", "5", "10", "20" }[cp - 0x10879];
                    else if (cp >= 0x108A7 && cp <= 0x108AF)
                        astral = new[] { "1", "2", "3", "4", "4", "5", "10", "20", "100" }[cp - 0x108A7];
                    else if (cp >= 0x108FB && cp <= 0x108FF)
                        astral = new[] { "1", "5", "10", "20", "100" }[cp - 0x108FB];
                    else if (cp >= 0x10916 && cp <= 0x1091B)
                        astral = new[] { "1", "10", "20", "100", "2", "3" }[cp - 0x10916];
                    else if (cp >= 0x10A40 && cp <= 0x10A48)
                        astral = new[] { "1", "2", "3", "4", "10", "20", "100", "1000", "1\u20442" }[cp - 0x10A40];
                    else if (cp >= 0x10A7D && cp <= 0x10A7E)
                        astral = new[] { "1", "50" }[cp - 0x10A7D];
                    else if (cp >= 0x10A9D && cp <= 0x10A9F)
                        astral = new[] { "1", "10", "20" }[cp - 0x10A9D];
                    else if (cp >= 0x10AEB && cp <= 0x10AEF)
                        astral = new[] { "1", "5", "10", "20", "100" }[cp - 0x10AEB];
                    else if (cp >= 0x10B58 && cp <= 0x10B5F)
                        astral = new[] { "1", "2", "3", "4", "10", "20", "100", "1000" }[cp - 0x10B58];
                    else if (cp >= 0x10B78 && cp <= 0x10B7F)
                        astral = new[] { "1", "2", "3", "4", "10", "20", "100", "1000" }[cp - 0x10B78];
                    else if (cp >= 0x10BA9 && cp <= 0x10BAF)
                        astral = new[] { "1", "2", "3", "4", "10", "20", "100" }[cp - 0x10BA9];
                    else if (cp >= 0x10CFA && cp <= 0x10CFF)
                        astral = new[] { "1", "5", "10", "50", "100", "1000" }[cp - 0x10CFA];
                    else if (cp >= 0x10F1D && cp <= 0x10F26)
                        astral = new[] { "1", "2", "3", "4", "5", "10", "20", "30", "100", "1\u20442" }[cp - 0x10F1D];
                    else if (cp >= 0x10F51 && cp <= 0x10F54)
                        astral = new[] { "1", "10", "20", "100" }[cp - 0x10F51];
                    else if (cp >= 0x10FC5 && cp <= 0x10FCB)
                        astral = new[] { "1", "2", "3", "4", "10", "20", "100" }[cp - 0x10FC5];
                    // Meroitic/Brahmi/Sinhala/Ahom
                    // astral numeral glyphs are No
                    // (ui0407d27): reset the limit
                    // like garbage before. Append
                    // each glyph value like the
                    // trainer fold.
                    else if (cp >= 0x109BC && cp <= 0x109BD)
                        astral = new[] { "11\u204412", "1\u20442" }[cp - 0x109BC];
                    else if (cp >= 0x109C0 && cp <= 0x109CF)
                        astral = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "20", "30", "40", "50", "60", "70" }[cp - 0x109C0];
                    else if (cp >= 0x109D2 && cp <= 0x109F5)
                        astral = new[] { "100", "200", "300", "400", "500", "600", "700", "800", "900", "1000", "2000", "3000", "4000", "5000", "6000", "7000", "8000", "9000", "10000", "20000", "30000", "40000", "50000", "60000", "70000", "80000", "90000", "100000", "200000", "300000", "400000", "500000", "600000", "700000", "800000", "900000" }[cp - 0x109D2];
                    else if (cp >= 0x109F6 && cp <= 0x109FF)
                        astral = new[] { "1\u204412", "2\u204412", "3\u204412", "4\u204412", "5\u204412", "6\u204412", "7\u204412", "8\u204412", "9\u204412", "10\u204412" }[cp - 0x109F6];
                    else if (cp >= 0x11052 && cp <= 0x11065)
                        astral = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "20", "30", "40", "50", "60", "70", "80", "90", "100", "1000" }[cp - 0x11052];
                    else if (cp >= 0x111E1 && cp <= 0x111F4)
                        astral = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "20", "30", "40", "50", "60", "70", "80", "90", "100", "1000" }[cp - 0x111E1];
                    else if (cp >= 0x1173A && cp <= 0x1173B)
                        astral = new[] { "10", "20" }[cp - 0x1173A];
                    // Warang/Bhaiksuki/Tamil/Pahawh/
                    // Medefaidrin/dingbat astral
                    // numeral glyphs are No
                    // (ui0437d27): reset the limit
                    // like garbage before. Append
                    // each glyph value like the
                    // trainer fold; dingbat comma/
                    // full-stop is a separator the
                    // numeric parser strips, so
                    // only its digit appends.
                    else if (cp >= 0x118EA && cp <= 0x118F2)
                        astral = new[] { "10", "20", "30", "40", "50", "60", "70", "80", "90" }[cp - 0x118EA];
                    else if (cp >= 0x11C5A && cp <= 0x11C6C)
                        astral = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "20", "30", "40", "50", "60", "70", "80", "90", "100" }[cp - 0x11C5A];
                    else if (cp >= 0x11FC0 && cp <= 0x11FD4)
                        astral = new[] { "1\u2044320", "1\u2044160", "1\u204480", "1\u204464", "1\u204440", "1\u204432", "3\u204480", "3\u204464", "1\u204420", "1\u204416", "1\u204416", "1\u204410", "1\u20448", "3\u204420", "3\u204416", "1\u20445", "1\u20444", "1\u20442", "1\u20442", "3\u20444", "1\u2044320" }[cp - 0x11FC0];
                    else if (cp >= 0x16B5B && cp <= 0x16B61)
                        astral = new[] { "10", "100", "10000", "1000000", "100000000", "10000000000", "1000000000000" }[cp - 0x16B5B];
                    else if (cp >= 0x16E80 && cp <= 0x16E96)
                        astral = new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15", "16", "17", "18", "19", "1", "2", "3" }[cp - 0x16E80];
                    else if (cp >= 0x1F100 && cp <= 0x1F10C)
                        astral = new[] { "0", "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "0" }[cp - 0x1F100];
                    if (astral != null)
                    {
                        chars.Append(astral);
                        i++;
                        continue;
                    }
                    // Any other supplementary decimal digit
                    // (Osmanya, Adlam, ...): category Nd.
                    if (CharUnicodeInfo.GetUnicodeCategory(t, i) ==
                            UnicodeCategory.DecimalDigitNumber)
                    {
                        chars.Append((char)('0' + (int)
                            CharUnicodeInfo.GetNumericValue(t, i)));
                        i++;
                        continue;
                    }
                }
                // Combining Devanagari digits are Mn,
                // not Nd (ui0107d27), like Grantha.
                if (c >= '\uA8E0' && c <= '\uA8E9')
                {
                    chars.Append((char)(
                        '0' + (c - '\uA8E0')));
                    continue;
                }
                // Ethiopic/Tamil/Malayalam numeral
                // glyphs are No, not Nd (ui0137d27):
                // reset the limit like garbage
                // before. Append each glyph value
                // like the trainer fold.
                if (c >= '\u1369' && c <= '\u137C')
                {
                    chars.Append(c <= '\u1371'
                        ? (c - '\u1368').ToString()
                        : c <= '\u137A'
                        ? ((c - '\u1371') * 10).ToString()
                        : c == '\u137B' ? "100" : "10000");
                    continue;
                }
                if ((c >= '\u0BF0' && c <= '\u0BF2') ||
                    (c >= '\u0D70' && c <= '\u0D72'))
                {
                    int off = c >= '\u0D70'
                        ? c - '\u0D70' : c - '\u0BF0';
                    chars.Append(off == 0 ? "10"
                        : off == 1 ? "100" : "1000");
                    continue;
                }
                // Archaic Roman (Nl), negative/double
                // circled and black-square circled
                // tens (No) survive FormKC (ui0207d27):
                // reset the limit like garbage before.
                // Append each glyph value like the
                // trainer fold; reversed-C U+2183/2184
                // are letters and stay below.
                if (c >= '\u2180' && c <= '\u2188' &&
                    c != '\u2183' && c != '\u2184')
                {
                    chars.Append(c == '\u2180' ? "1000"
                        : c == '\u2181' ? "5000"
                        : c == '\u2182' ? "10000"
                        : c == '\u2185' ? "6"
                        : c == '\u2186' ? "50"
                        : c == '\u2187' ? "50000" : "100000");
                    continue;
                }
                if (c >= '\u24EB' && c <= '\u24FF')
                {
                    chars.Append(c <= '\u24F4'
                        ? (c - '\u24EB' + 11).ToString()
                        : c <= '\u24FE'
                        ? (c - '\u24F5' + 1).ToString() : "0");
                    continue;
                }
                if (c >= '\u3248' && c <= '\u324F')
                {
                    chars.Append(((c - '\u3248' + 1) * 10)
                        .ToString());
                    continue;
                }
                string bmpNum = BmpNumeralGlyph(c);
                if (bmpNum != null)
                { chars.Append(bmpNum); continue; }
                // Any BMP decimal digit (Devanagari, Bengali,
                // Thai, ...): pasted values in those scripts
                // reset the limit like garbage. Category Nd
                // only, so fractions/superscripts stay below.
                if (CharUnicodeInfo.GetUnicodeCategory(c) ==
                        UnicodeCategory.DecimalDigitNumber)
                {
                    chars.Append((char)(
                        '0' + (int)char.GetNumericValue(c)));
                    continue;
                }
                // Circled / parenthesized / super- / subscript
                // digits and signs (⑤⓪⓪, ⁵⁰⁰, ₅₀₀, ⁻500).
                int decorated = DecoratedDigit(c);
                if (decorated >= 0)
                {
                    chars.Append((char)('0' + decorated));
                    continue;
                }
                // Keycap/enclosing marks (the emoji digit form
                // a pasted value carries) decorate the digit.
                if (c == '\u20E3' || c == '\u20DD' ||
                    c == '\u20DE' || c == '\uFE0F')
                    continue;
                // Fullwidth letters fold so fullwidth hex /
                // scientific forms parse like ASCII ones.
                if (c >= '\uFF21' && c <= '\uFF5A')
                    c = (char)(c - 0xFEE0);
                if (c == '\u207B' || c == '\u208B') c = '-';
                else if (c == '\u207A' || c == '\u208A') c = '+';
                if (c >= '\u06F0' && c <= '\u06F9') c = (char)('0' + (c - '\u06F0'));
                else if (c >= '\u0660' && c <= '\u0669') c = (char)('0' + (c - '\u0660'));
                // Fullwidth digits from a pasted value ("５００")
                // failed the parse and reset the limit.
                else if (c >= '\uFF10' && c <= '\uFF19') c = (char)('0' + (c - '\uFF10'));
                // Pasted sign forms: Unicode minus and fullwidth
                // plus/minus failed the parse and reset the limit.
                else if (c == '\u2212' || c == '\uFF0D') c = '-';
                else if (c == '\uFF0B') c = '+';
                // Arabic decimal separator, normalised so a
                // trailing zero fraction can be recognised below.
                else if (c == '\u066B') c = '.';
                // Swiss apostrophe grouping ("1'000"): an
                // apostrophe between characters is grouping,
                // never a quote (outer quotes stripped above).
                else if ((c == '\'' || c == '\u2019') &&
                         i > 0 && i < t.Length - 1)
                    continue;
                // Fullwidth comma is grouping and fullwidth
                // full-stop is the decimal point: "１，０００" /
                // "５００．０" reset the limit while the ASCII
                // and fullwidth-digit forms parsed.
                else if (c == '\uFF0C') continue;
                else if (c == '\uFF0E') c = '.';
                else if (c == '\uFF08') c = '(';
                else if (c == '\uFF09') c = ')';
                // Thousands separators as typed in fa/en
                // ("۱٬۰۰۰", "1,000", "1 000") are grouping, not
                // garbage that resets the limit to the fallback.
                else if (c == '\u066C' || c == ',' || c == '_' ||
                         // Any Unicode whitespace is grouping:
                         // tab (Excel paste "1\t000"), figure
                         // space and narrow no-break space (the
                         // separators models/locales emit) reset
                         // the limit like garbage.
                         char.IsWhiteSpace(c) ||
                         // Bidi/format marks routine in pasted fa
                         // text (RLM/LRM/ALM, ZWNJ/ZWJ, embeddings,
                         // isolates, BOM): "‏۵۰۰‏" failed the parse
                         // and silently reset the limit.
                         c == '\u200C' || c == '\u200D' ||
                         c == '\u200E' || c == '\u200F' ||
                         c == '\u061C' || c == '\uFEFF' ||
                         (c >= '\u202A' && c <= '\u202E') ||
                         (c >= '\u2066' && c <= '\u2069'))
                    continue;
                chars.Append(c);
            }
            string digits = chars.ToString();
            // Excel accounting negative ("(500)"): parentheses
            // around a plain unsigned number are the sign.
            if (digits.Length > 2 && digits[0] == '(' &&
                digits[digits.Length - 1] == ')')
            {
                string inner = digits.Substring(
                    1, digits.Length - 2);
                if (inner.IndexOfAny(
                        new[] { '(', ')', '+', '-' }) < 0)
                    digits = "-" + inner;
            }
            // Excel trailing-minus negative ("500-"): the sign
            // at the end is still a sign, not garbage resetting
            // the limit to the fallback.
            if (digits.Length > 1 &&
                digits[digits.Length - 1] == '-' &&
                digits[0] != '-' && digits[0] != '+')
                digits = "-" + digits.Substring(
                    0, digits.Length - 1);
            // Hex ("0x1F4"), scientific ("5e2", "1.5e3") and
            // multi-dot grouping ("1.000.000") forms a pasted
            // config/model value carries: integral results
            // only, overflow saturates like a huge digit run.
            if (TryParseHexScientificGrouped(digits, out value))
                return true;
            if (digits.IndexOfAny(new[] { 'x', 'X', 'e', 'E' }) >= 0 &&
                digits.Length > 1)
            {
                // A malformed hex/scientific shape ("0x", "5e",
                // "5.55e1") is garbage, not a decimal below.
                bool onlyShape = true;
                foreach (char c in digits)
                    if (!((c >= '0' && c <= '9') || c == '.' ||
                          c == '+' || c == '-' || c == 'x' ||
                          c == 'X' || c == 'e' || c == 'E' ||
                          (c >= 'a' && c <= 'f') ||
                          (c >= 'A' && c <= 'F')))
                        onlyShape = false;
                if (onlyShape) return false;
            }
            // A pasted "500.0" / fa decimal-zero is the integer
            // 500, not garbage resetting to the fallback. Only an
            // all-zero fraction is dropped; a real fraction and a
            // second decimal point still fail below.
            int dot = digits.IndexOf('.');
            // "500." (trailing decimal point, typed/pasted) is
            // the integer too: the empty fraction is all-zero.
            if (dot > 0 && dot == digits.LastIndexOf('.'))
            {
                bool zeroFraction = true;
                for (int i = dot + 1; i < digits.Length; i++)
                    if (digits[i] != '0') zeroFraction = false;
                if (zeroFraction) digits = digits.Substring(0, dot);
            }
            if (int.TryParse(digits, out value)) return true;
            // Overflow saturates instead of failing: a typed
            // 9999999999 fell back to the default limit rather
            // than clamping to the maximum (and a huge negative
            // to the minimum). Only a pure signed digit run
            // saturates; trailing garbage still fails.
            int start = (digits.Length > 0 &&
                (digits[0] == '+' || digits[0] == '-')) ? 1 : 0;
            if (digits.Length - start < 10) return false;
            for (int i = start; i < digits.Length; i++)
                if (digits[i] < '0' || digits[i] > '9') return false;
            value = digits[0] == '-' ? int.MinValue : int.MaxValue;
            return true;
        }

        private static bool TryParseHexScientificGrouped(
            string digits, out int value)
        {
            value = 0;
            string t = digits;
            bool negative = false;
            if (t.Length > 0 && (t[0] == '+' || t[0] == '-'))
            {
                negative = t[0] == '-';
                t = t.Substring(1);
            }
            if (t.Length == 0) return false;
            // Multi-dot thousands grouping: 1.000.000 (a single
            // dot stays the decimal-zero form handled later).
            if (t.IndexOf('.') >= 0 &&
                t.IndexOf('.') != t.LastIndexOf('.'))
            {
                string[] groups = t.Split('.');
                bool grouped = groups[0].Length >= 1 &&
                    groups[0].Length <= 3;
                foreach (string g in groups)
                {
                    if (g.Length == 0) grouped = false;
                    foreach (char c in g)
                        if (c < '0' || c > '9') grouped = false;
                }
                for (int i = 1; i < groups.Length; i++)
                    if (groups[i].Length != 3) grouped = false;
                if (!grouped) return false;
                long groupedValue;
                if (!long.TryParse(string.Concat(groups),
                        out groupedValue))
                    groupedValue = long.MaxValue;
                value = Saturate(negative, groupedValue);
                return true;
            }
            // Binary/octal ("0b111110100", "0o764") from a pasted
            // config value: integral, saturating like hex.
            if (t.Length > 2 &&
                (t.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ||
                 t.StartsWith("0o", StringComparison.OrdinalIgnoreCase)))
            {
                int radix = t[1] == 'b' || t[1] == 'B' ? 2 : 8;
                long acc = 0;
                foreach (char c in t.Substring(2))
                {
                    int digit = c - '0';
                    if (digit < 0 || digit >= radix) return false;
                    acc = acc > (long.MaxValue - digit) / radix
                        ? long.MaxValue : acc * radix + digit;
                }
                value = Saturate(negative, acc);
                return true;
            }
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (t.Length == 2) return false;
                long hex;
                if (!long.TryParse(t.Substring(2),
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out hex))
                {
                    foreach (char c in t.Substring(2))
                        if (!((c >= '0' && c <= '9') ||
                              (c >= 'a' && c <= 'f') ||
                              (c >= 'A' && c <= 'F')))
                            return false;
                    hex = long.MaxValue;
                }
                value = Saturate(negative, hex);
                return true;
            }
            int e = t.IndexOfAny(new[] { 'e', 'E' });
            if (e > 0 && e == t.LastIndexOfAny(
                    new[] { 'e', 'E' }))
            {
                decimal mantissa;
                // Exponent past e30 ("1e100" from a pasted
                // config) reset the limit to the fallback
                // instead of saturating like "1e30" and every
                // huge digit run. Parse it clamped, saturate
                // positive, keep tiny non-integral negative
                // forms ("5e-100") garbage, and 0e999 is 0.
                long exponent = 0;
                string expText = t.Substring(e + 1);
                int expStart = expText.Length > 0 &&
                    (expText[0] == '+' || expText[0] == '-') ? 1 : 0;
                if (expStart >= expText.Length) return false;
                for (int i = expStart; i < expText.Length; i++)
                {
                    if (expText[i] < '0' || expText[i] > '9')
                        return false;
                    if (exponent < 100000)
                        exponent = exponent * 10 +
                            (expText[i] - '0');
                }
                if (expStart == 1 && expText[0] == '-')
                    exponent = -exponent;
                if (!decimal.TryParse(t.Substring(0, e),
                        NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,
                        out mantissa))
                {
                    // Mantissa beyond decimal range with a
                    // non-negative exponent is still a huge
                    // integral value, not garbage.
                    bool anyNonZero = false;
                    foreach (char c in t.Substring(0, e))
                    {
                        if (c >= '1' && c <= '9') anyNonZero = true;
                        else if (c != '0' && c != '.') return false;
                    }
                    if (!anyNonZero) { value = 0; return true; }
                    if (exponent < 0) return false;
                    value = negative
                        ? int.MinValue : int.MaxValue;
                    return true;
                }
                if (mantissa == 0) { value = 0; return true; }
                if (exponent > 10000)
                {
                    value = negative
                        ? int.MinValue : int.MaxValue;
                    return true;
                }
                if (exponent < -10000) return false;
                decimal result = mantissa;
                try
                {
                    for (long i = 0; i < Math.Abs(exponent); i++)
                    {
                        result = exponent > 0
                            ? result * 10m : result / 10m;
                        // Saturate once integral and past int
                        // range: multiplying on to "5e30" threw
                        // OverflowException out of this Try*
                        // parse (decimal caps near 7.9e28)
                        // instead of clamping like hex/grouped.
                        if (exponent > 0 &&
                            result > int.MaxValue &&
                            result == decimal.Truncate(result))
                        {
                            value = negative
                                ? int.MinValue : int.MaxValue;
                            return true;
                        }
                    }
                }
                catch (OverflowException)
                {
                    value = negative ? int.MinValue : int.MaxValue;
                    return true;
                }
                // Underflow to exactly 0 from a nonzero
                // mantissa is a tiny fraction, not zero.
                if (result == 0) return false;
                if (result != decimal.Truncate(result))
                    return false;
                if (result > int.MaxValue)
                {
                    value = negative ? int.MinValue : int.MaxValue;
                    return true;
                }
                value = (int)result;
                if (negative) value = -value;
                return true;
            }
            return false;
        }

        private static int Saturate(bool negative, long magnitude)
        {
            if (magnitude > int.MaxValue)
                return negative ? int.MinValue : int.MaxValue;
            return negative ? -(int)magnitude : (int)magnitude;
        }

        // One decorated digit (circled, parenthesized, super- or
        // subscript), or -1 when the char is not one.
        private static int DecoratedDigit(char c)
        {
            if (c >= '\u2460' && c <= '\u2468') return c - '\u2460' + 1;
            if (c == '\u24EA') return 0;
            if (c >= '\u2474' && c <= '\u247C') return c - '\u2474' + 1;
            if (c == '\u2070' || c == '\u2080') return 0;
            if (c == '\u00B9') return 1;
            if (c == '\u00B2') return 2;
            if (c == '\u00B3') return 3;
            if (c >= '\u2074' && c <= '\u2079') return c - '\u2074' + 4;
            if (c >= '\u2081' && c <= '\u2089') return c - '\u2080';
            return -1;
        }

        /// <summary>Execution delay to persist from the Settings controls.
        /// Teaching mode keeps its 800 ms floor (its hint promises it);
        /// visible-steps off + teaching off means no staged delay; a
        /// sub-slider current delay (chat Instant = 1 ms) survives a
        /// Settings save that left the slider at its clamped minimum.</summary>
        public static int ExecutionDelayForSave(bool visibleSteps,
            bool teachingMode, int sliderValue, int currentDelayMs)
        {
            return ExecutionDelayForSave(visibleSteps, teachingMode,
                sliderValue, currentDelayMs, false);
        }

        /// <summary>Slider-untouched variant: the snap-to-tick slider
        /// cannot represent every stored delay (Normal 250 ms on a
        /// 100 ms tick grid snaps to 200/300 on load), so merely
        /// opening and leaving Settings silently rewrote the pace.
        /// When the user never moved the slider, the stored delay
        /// survives verbatim (teaching floor still applies).</summary>
        public static int ExecutionDelayForSave(bool visibleSteps,
            bool teachingMode, int sliderValue, int currentDelayMs,
            bool sliderUntouchedSinceLoad)
        {
            // Clamp both inputs: a hand-edited settings value or a
            // tool-set delay must not persist an absurd pace.
            sliderValue = Math.Max(0, Math.Min(5000, sliderValue));
            currentDelayMs = Math.Max(0, Math.Min(5000, currentDelayMs));
            int delay = visibleSteps ? sliderValue : 0;
            if (visibleSteps && sliderUntouchedSinceLoad &&
                currentDelayMs > 0)
                delay = currentDelayMs;
            else if (visibleSteps && currentDelayMs > 0 &&
                currentDelayMs < 100 && sliderValue <= 100)
                delay = currentDelayMs;
            if (teachingMode) delay = Math.Max(800, delay);
            return delay;
        }

        /// <summary>Monitor-safe token for a user-typed id (model /
        /// provider / skill): only a plain id-shaped value is
        /// recorded; anything else (a key pasted into the model
        /// box, detail-forging ';'/'=') becomes "&lt;invalid&gt;" so
        /// the bug file never carries it, even in structured
        /// fields that bypass detail redaction.</summary>
        public static string SafeMonitorToken(string value)
        {
            string v = (value ?? "").Trim();
            if (v.Length == 0 || v.Length > 80) return "<invalid>";
            for (int i = 0; i < v.Length; i++)
            {
                char c = v[i];
                bool ok = (c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '.' || c == '-' || c == '_' || c == '/' ||
                    c == ':' || c == '+' ||
                    // mon1337: Cloudflare @cf/... model ids;
                    // '@' only leading, so emails stay invalid.
                    (c == '@' && i == 0);
                if (!ok) return "<invalid>";
            }
            // UUID-shaped generic API keys (8-4-4-4-12 hex)
            // carry '-' separators, so the opaque-token gate
            // below recorded them verbatim in the bug file.
            // No model/provider id is a bare UUID.
            if (v.Length == 36 && v[8] == '-' && v[13] == '-' &&
                v[18] == '-' && v[23] == '-')
            {
                bool uuid = true;
                for (int i = 0; i < v.Length; i++)
                {
                    if (i == 8 || i == 13 || i == 18 || i == 23)
                        continue;
                    char c = v[i];
                    if (!((c >= '0' && c <= '9') ||
                          (c >= 'a' && c <= 'f') ||
                          (c >= 'A' && c <= 'F')))
                        uuid = false;
                }
                if (uuid) return "<invalid>";
            }
            // Key-shaped long opaque tokens are never model ids.
            if (v.Length >= 32 && v.IndexOfAny(
                    new[] { '.', '-', '_', '/', ':', '+' }) < 0)
                return "<invalid>";
            // A pasted API key carries separators ("sk-proj-…",
            // "sk-ant-…", "AIza…"): the separator check above
            // recorded it verbatim in the bug file. Known key
            // prefixes are never model/provider ids.
            string lower = v.ToLowerInvariant();
            // Short key shapes the length gate below missed:
            // AWS access-key ids are 20 chars with no separator,
            // Slack/GitLab/Stripe tokens carry separators under
            // 32 chars, and a JWT pasted as a model id recorded
            // verbatim. None is ever a model/provider id.
            if (lower.StartsWith("akia", StringComparison.Ordinal) ||
                lower.StartsWith("asia", StringComparison.Ordinal) ||
                lower.StartsWith("xoxb-", StringComparison.Ordinal) ||
                lower.StartsWith("xoxp-", StringComparison.Ordinal) ||
                lower.StartsWith("xoxa-", StringComparison.Ordinal) ||
                lower.StartsWith("xoxr-", StringComparison.Ordinal) ||
                lower.StartsWith("xoxs-", StringComparison.Ordinal) ||
                lower.StartsWith("glpat-", StringComparison.Ordinal) ||
                lower.StartsWith("sk_live_", StringComparison.Ordinal) ||
                lower.StartsWith("rk_live_", StringComparison.Ordinal) ||
                // More credential shapes recorded verbatim: Google
                // OAuth, Groq, Perplexity, npm, DigitalOcean,
                // Shopify, and short anthropic/hf/xai values under
                // the >= 32 gate below. None is a model id.
                lower.StartsWith("ya29.", StringComparison.Ordinal) ||
                lower.StartsWith("gsk_", StringComparison.Ordinal) ||
                lower.StartsWith("pplx-", StringComparison.Ordinal) ||
                lower.StartsWith("npm_", StringComparison.Ordinal) ||
                lower.StartsWith("dop_v1_", StringComparison.Ordinal) ||
                lower.StartsWith("shpat_", StringComparison.Ordinal) ||
                lower.StartsWith("sk-ant-", StringComparison.Ordinal) ||
                lower.StartsWith("sk-proj-", StringComparison.Ordinal) ||
                lower.StartsWith("hf_", StringComparison.Ordinal) ||
                lower.StartsWith("xai-", StringComparison.Ordinal) ||
                // Short generic shapes the old >= 32 gate missed:
                // a truncated/legacy sk-/ghp_/AIza value pasted
                // into the model box recorded verbatim. No real
                // model/provider id starts with these prefixes
                // ("sklearn-…" has no separator and stays).
                lower.StartsWith("sk-", StringComparison.Ordinal) ||
                lower.StartsWith("sk_", StringComparison.Ordinal) ||
                v.StartsWith("AIza", StringComparison.Ordinal) ||
                lower.StartsWith("ghp_", StringComparison.Ordinal) ||
                lower.StartsWith("gho_", StringComparison.Ordinal) ||
                lower.StartsWith("ghu_", StringComparison.Ordinal) ||
                lower.StartsWith("ghs_", StringComparison.Ordinal) ||
                lower.StartsWith("ghr_", StringComparison.Ordinal) ||
                lower.StartsWith("github_pat_", StringComparison.Ordinal) ||
                // Stripe webhook/publishable, SendGrid, Replicate,
                // PyPI, Slack app, DigitalOcean oauth/refresh and
                // the other Shopify shapes: none is a model id.
                lower.StartsWith("whsec_", StringComparison.Ordinal) ||
                lower.StartsWith("pk_live_", StringComparison.Ordinal) ||
                lower.StartsWith("sg.", StringComparison.Ordinal) ||
                lower.StartsWith("r8_", StringComparison.Ordinal) ||
                lower.StartsWith("pypi-", StringComparison.Ordinal) ||
                lower.StartsWith("xapp-", StringComparison.Ordinal) ||
                lower.StartsWith("doo_v1_", StringComparison.Ordinal) ||
                lower.StartsWith("dor_v1_", StringComparison.Ordinal) ||
                lower.StartsWith("shppa_", StringComparison.Ordinal) ||
                lower.StartsWith("shpca_", StringComparison.Ordinal) ||
                lower.StartsWith("shpss_", StringComparison.Ordinal) ||
                // Stripe test, Slack config, Databricks, Sentry,
                // Supabase, Linear, Figma and Tavily shapes.
                lower.StartsWith("rk_test_", StringComparison.Ordinal) ||
                lower.StartsWith("pk_test_", StringComparison.Ordinal) ||
                lower.StartsWith("xoxe-", StringComparison.Ordinal) ||
                lower.StartsWith("sntryu_", StringComparison.Ordinal) ||
                lower.StartsWith("sbp_", StringComparison.Ordinal) ||
                lower.StartsWith("lin_api_", StringComparison.Ordinal) ||
                lower.StartsWith("figd_", StringComparison.Ordinal) ||
                lower.StartsWith("tvly-", StringComparison.Ordinal) ||
                // Google OAuth client secret, Brevo, PlanetScale,
                // Doppler, Vault, Resend, Cerebras, Supabase
                // secret, GitLab deploy, Atlassian, Vercel and
                // Cloudflare shapes: none is a model id.
                lower.StartsWith("gocspx-", StringComparison.Ordinal) ||
                lower.StartsWith("xkeysib-", StringComparison.Ordinal) ||
                lower.StartsWith("pscale_tkn_", StringComparison.Ordinal) ||
                lower.StartsWith("pscale_pw_", StringComparison.Ordinal) ||
                lower.StartsWith("dp.st.", StringComparison.Ordinal) ||
                lower.StartsWith("dp.pt.", StringComparison.Ordinal) ||
                // Doppler CLI/SCIM/audit, Vault recovery,
                // Amazon MWS/LWA-client-secret and
                // Dynatrace shapes (ui0007d27): recorded
                // verbatim beside dp.st./hvs. before.
                // (Atza|/FlyV1 carry '|'/' ' and already
                // fail the id-char gate above.)
                lower.StartsWith("dp.ct.", StringComparison.Ordinal) ||
                lower.StartsWith("dp.scim.", StringComparison.Ordinal) ||
                lower.StartsWith("dp.audit.", StringComparison.Ordinal) ||
                lower.StartsWith("hvr.", StringComparison.Ordinal) ||
                lower.StartsWith("amzn.", StringComparison.Ordinal) ||
                lower.StartsWith("amzn1.", StringComparison.Ordinal) ||
                lower.StartsWith("dt0c01.", StringComparison.Ordinal) ||
                // Kaggle/Yandex/Akamai/Honeycomb/
                // Roboflow shapes (ui0107d27):
                // recorded verbatim beside the
                // Doppler/Vault prefixes before.
                // crates.io cio and Fauna fnA are
                // length-gated below (short cio/fna
                // model ids stay).
                lower.StartsWith("kgat_", StringComparison.Ordinal) ||
                lower.StartsWith("y0__", StringComparison.Ordinal) ||
                lower.StartsWith("akab-", StringComparison.Ordinal) ||
                lower.StartsWith("hcmk_", StringComparison.Ordinal) ||
                lower.StartsWith("rf_", StringComparison.Ordinal) ||
                (v.Length >= 35 &&
                 lower.StartsWith("cio", StringComparison.Ordinal)) ||
                (v.Length >= 36 &&
                 lower.StartsWith("fna", StringComparison.Ordinal)) ||
                // Duffel/Frame.io/HubSpot/Prefect/
                // Samsara/Shippo/Typeform shapes
                // (ui0137d27): recorded verbatim
                // beside the Kaggle prefixes before.
                // EasyPost EZAK/EZTK is length-gated
                // below (short ezak model ids stay).
                lower.StartsWith("duffel_", StringComparison.Ordinal) ||
                lower.StartsWith("fio-u-", StringComparison.Ordinal) ||
                lower.StartsWith("pat-na1-", StringComparison.Ordinal) ||
                lower.StartsWith("pat-eu1-", StringComparison.Ordinal) ||
                lower.StartsWith("pnu_", StringComparison.Ordinal) ||
                lower.StartsWith("samsara_api_", StringComparison.Ordinal) ||
                lower.StartsWith("shippo_", StringComparison.Ordinal) ||
                lower.StartsWith("tfp_", StringComparison.Ordinal) ||
                (v.Length >= 36 &&
                 (lower.StartsWith("ezak", StringComparison.Ordinal) ||
                  lower.StartsWith("eztk", StringComparison.Ordinal))) ||
                // Ory/Cal.com/Covalent/QuickNode/
                // Teamwork shapes (ui0207d27):
                // recorded verbatim beside the
                // Duffel prefixes before. QuickNode
                // QN_ is length-gated below (short
                // qn- model ids stay).
                lower.StartsWith("ory_pat_", StringComparison.Ordinal) ||
                lower.StartsWith("cal_live_", StringComparison.Ordinal) ||
                lower.StartsWith("cal_test_", StringComparison.Ordinal) ||
                lower.StartsWith("cqt_", StringComparison.Ordinal) ||
                lower.StartsWith("twp_", StringComparison.Ordinal) ||
                (v.Length >= 24 &&
                 lower.StartsWith("qn_", StringComparison.Ordinal)) ||
                // Builder/Airtable/ClickUp/
                // Contentstack shapes (ui0237d27):
                // recorded verbatim beside the Ory
                // prefixes before (Cloudflare
                // cfut_/cfat_ already below). blt,
                // pk_ and pat are length-gated
                // (short blt-/pk_ model ids stay).
                // NVIDIA/Vercel/Cloudflare-global/
                // Wrangler shapes (ui0307d27):
                // recorded verbatim beside the
                // Builder prefixes before (vcp_
                // already below). Length-gated
                // (short nvapi-/cfk- ids stay).
                (v.Length >= 24 &&
                 (lower.StartsWith("nvapi-", StringComparison.Ordinal) ||
                  lower.StartsWith("cfk_", StringComparison.Ordinal) ||
                  lower.StartsWith("cfoat_", StringComparison.Ordinal))) ||
                // Adafruit/Branch/Clojars/Ionic
                // shapes (ui0337d27): recorded
                // verbatim beside the NVIDIA
                // prefixes before. aio_/ion_ are
                // length-gated (short aio_/ion_
                // model ids stay).
                lower.StartsWith("secret_live_", StringComparison.Ordinal) ||
                lower.StartsWith("secret_test_", StringComparison.Ordinal) ||
                lower.StartsWith("clojars_", StringComparison.Ordinal) ||
                (v.Length >= 24 &&
                 (lower.StartsWith("aio_", StringComparison.Ordinal) ||
                  lower.StartsWith("ion_", StringComparison.Ordinal))) ||
                // Fastmail/Honeybadger/Retool/Wix
                // shapes (ui0407d27): recorded
                // verbatim beside the Adafruit
                // prefixes before. hbp_/ist. are
                // length-gated (short hbp_/ist.
                // model ids stay).
                lower.StartsWith("fmu1-", StringComparison.Ordinal) ||
                lower.StartsWith("retool_ak_", StringComparison.Ordinal) ||
                (v.Length >= 24 &&
                 (lower.StartsWith("hbp_", StringComparison.Ordinal) ||
                  lower.StartsWith("ist.", StringComparison.Ordinal))) ||
                // sktsec_/pat./v2x/rc_/cpk_/pl_/
                // tly- shapes (ui0437d27):
                // recorded verbatim beside the
                // Fastmail prefixes before. The
                // short prefixes are length-gated
                // (short pat./v2x/rc_/cpk_/pl_/
                // tly- model ids stay).
                lower.StartsWith("sktsec_", StringComparison.Ordinal) ||
                (v.Length >= 24 &&
                 (lower.StartsWith("pat.", StringComparison.Ordinal) ||
                  lower.StartsWith("v2x", StringComparison.Ordinal) ||
                  lower.StartsWith("rc_", StringComparison.Ordinal) ||
                  lower.StartsWith("cpk_", StringComparison.Ordinal) ||
                  lower.StartsWith("pl_", StringComparison.Ordinal) ||
                  lower.StartsWith("tly-", StringComparison.Ordinal))) ||
                // Sendbird/Mapbox-secret/Lob
                // shapes (ui0507d27): recorded
                // verbatim beside the sktsec_
                // prefixes before (Sendbird
                // already fails the opaque gate
                // above). Length-gated (short
                // sk.eyj-/live_/test_ model ids
                // stay).
                (v.Length >= 24 &&
                 lower.StartsWith("sk.eyj", StringComparison.Ordinal)) ||
                (v.Length >= 45 &&
                 (lower.StartsWith("live_", StringComparison.Ordinal) ||
                  lower.StartsWith("test_", StringComparison.Ordinal))) ||
                // Missive/Plane/LiveChat shapes
                // (ui0537d27): recorded verbatim
                // beside the Lob prefixes before.
                // Length-gated (short missive-/
                // plane_ model ids stay).
                (v.Length >= 32 &&
                 lower.StartsWith("missive_pat-", StringComparison.Ordinal)) ||
                (v.Length >= 30 &&
                 lower.StartsWith("plane_api_", StringComparison.Ordinal)) ||
                (v.Length >= 24 &&
                 lower.StartsWith("dal:", StringComparison.Ordinal)) ||
                // Flagsmith/GrowthBook/Kit shapes
                // (ui0607d27): recorded verbatim
                // beside the Missive prefixes
                // before. Length-gated (short
                // ser./secret_/kit- model ids
                // stay).
                (v.Length >= 24 &&
                 (lower.StartsWith("ser.", StringComparison.Ordinal) ||
                  lower.StartsWith("secret_", StringComparison.Ordinal) ||
                  lower.StartsWith("kit_", StringComparison.Ordinal))) ||
                // Backblaze K00 shape (ui0637d27):
                // recorded verbatim beside the
                // Kit prefix before. Length-gated
                // (short K00 model ids stay).
                (v.Length >= 31 &&
                 lower.StartsWith("k00", StringComparison.Ordinal)) ||
                // Notion/Apify/dbt Cloud shapes
                // (ui0707d27): collector rejected
                // ntn_/apify_api_/dbtc_ but they
                // were recorded verbatim here.
                // Length-gated to the collector
                // totals (short slugs stay).
                (v.Length >= 24 &&
                 lower.StartsWith("ntn_", StringComparison.Ordinal)) ||
                (v.Length >= 30 &&
                 lower.StartsWith("apify_api_", StringComparison.Ordinal)) ||
                (v.Length >= 21 &&
                 lower.StartsWith("dbtc_", StringComparison.Ordinal)) ||
                // Captcha shapes (ui0737d27):
                // reCAPTCHA 6L..40 / Turnstile
                // 0x4AAAAAAA.. site and secret
                // share one shape, so length-
                // gated conservative parity with
                // the collector (separator forms
                // slipped the opaque gate; short
                // slugs and hCaptcha UUID sitekey
                // stay, 0x+40hex secret gated).
                (v.Length >= 40 &&
                 lower.StartsWith("6l", StringComparison.Ordinal)) ||
                (v.Length >= 26 &&
                 lower.StartsWith("0x4aaaaaaa", StringComparison.Ordinal)) ||
                (v.Length == 42 &&
                 lower.StartsWith("0x", StringComparison.Ordinal)) ||
                // Xendit/Radar secrets (ui0807d27):
                // collector gated xnd_production_/
                // prj_*_sk_ but they recorded
                // verbatim here (xnd_development_
                // too); length-gated to collector
                // totals, public xnd_public_/
                // prj_*_pk_ and short slugs stay.
                (v.Length >= 31 &&
                 lower.StartsWith("xnd_production_", StringComparison.Ordinal)) ||
                (v.Length >= 32 &&
                 lower.StartsWith("xnd_development_", StringComparison.Ordinal)) ||
                (v.Length >= 28 &&
                 (lower.StartsWith("prj_live_sk_", StringComparison.Ordinal) ||
                  lower.StartsWith("prj_test_sk_", StringComparison.Ordinal))) ||
                // Foursquare/Bedrock shapes
                // (ui0837d27): collector gated
                // fsq3/ABSK/bedrock-api-key- but
                // they recorded verbatim here;
                // length-gated to collector
                // totals, short slugs stay.
                (v.Length >= 32 &&
                 lower.StartsWith("fsq3", StringComparison.Ordinal)) ||
                (v.Length >= 100 &&
                 lower.StartsWith("absk", StringComparison.Ordinal)) ||
                (v.Length >= 56 &&
                 lower.StartsWith("bedrock-api-key-", StringComparison.Ordinal)) ||
                // OneSignal org/app, Ory OAuth/
                // refresh and Doppler service-
                // account shapes (ui0907d27):
                // collector gated os_v2_app_/
                // ory_pat_/dp.st. but the org,
                // at/rt and dp.sa.<env>. siblings
                // recorded verbatim here;
                // length-gated to collector
                // totals, short slugs stay.
                (v.Length >= 26 &&
                 (lower.StartsWith("os_v2_org_", StringComparison.Ordinal) ||
                  lower.StartsWith("os_v2_app_", StringComparison.Ordinal))) ||
                (v.Length >= 27 &&
                 (lower.StartsWith("ory_at_", StringComparison.Ordinal) ||
                  lower.StartsWith("ory_rt_", StringComparison.Ordinal))) ||
                (v.Length >= 22 &&
                 lower.StartsWith("dp.sa.", StringComparison.Ordinal)) ||
                // PostHog/Grafana/Render/Netlify/
                // Square/Heroku shapes (ui0937d27):
                // collector gated phx_/glsa_/rnd_/
                // nfp_/sq0atp-/HRKU- but they
                // recorded verbatim here; length-
                // gated to collector totals, public
                // phc_ and short slugs stay.
                (v.Length >= 28 &&
                 lower.StartsWith("phx_", StringComparison.Ordinal)) ||
                (v.Length >= 25 &&
                 lower.StartsWith("glsa_", StringComparison.Ordinal)) ||
                (v.Length >= 20 &&
                 (lower.StartsWith("rnd_", StringComparison.Ordinal) ||
                  lower.StartsWith("nfp_", StringComparison.Ordinal))) ||
                (v.Length >= 23 &&
                 lower.StartsWith("sq0atp-", StringComparison.Ordinal)) ||
                (v.Length >= 21 &&
                 lower.StartsWith("hrku-", StringComparison.Ordinal)) ||
                // Tailscale/Sentry/Square/GitLab/
                // Axiom/Zuplo shapes (ui1007d27):
                // collector gated tskey-/sntrys_/
                // sq0csp-/glagent-/xapt-/zpka_ but
                // they recorded verbatim here;
                // length-gated to collector totals,
                // short slugs stay.
                (v.Length >= 26 &&
                 lower.StartsWith("tskey-", StringComparison.Ordinal)) ||
                (v.Length >= 27 &&
                 lower.StartsWith("sntrys_", StringComparison.Ordinal)) ||
                (v.Length >= 23 &&
                 lower.StartsWith("sq0csp-", StringComparison.Ordinal)) ||
                (v.Length >= 24 &&
                 lower.StartsWith("glagent-", StringComparison.Ordinal)) ||
                (v.Length >= 21 &&
                 (lower.StartsWith("xapt-", StringComparison.Ordinal) ||
                  lower.StartsWith("zpka_", StringComparison.Ordinal))) ||
                lower.StartsWith("bpk-", StringComparison.Ordinal) ||
                (v.Length >= 25 &&
                 lower.StartsWith("blt", StringComparison.Ordinal)) ||
                (v.Length >= 30 &&
                 lower.StartsWith("pk_", StringComparison.Ordinal)) ||
                (v.Length >= 40 &&
                 lower.StartsWith("pat", StringComparison.Ordinal) &&
                 v.IndexOf('.') == 17) ||
                lower.StartsWith("hvs.", StringComparison.Ordinal) ||
                lower.StartsWith("hvb.", StringComparison.Ordinal) ||
                lower.StartsWith("re_", StringComparison.Ordinal) ||
                lower.StartsWith("csk-", StringComparison.Ordinal) ||
                lower.StartsWith("sb_secret_", StringComparison.Ordinal) ||
                lower.StartsWith("sb_publishable_", StringComparison.Ordinal) ||
                lower.StartsWith("gldt-", StringComparison.Ordinal) ||
                lower.StartsWith("glrt-", StringComparison.Ordinal) ||
                lower.StartsWith("atatt", StringComparison.Ordinal) ||
                lower.StartsWith("vcp_", StringComparison.Ordinal) ||
                lower.StartsWith("cfut_", StringComparison.Ordinal) ||
                lower.StartsWith("cfat_", StringComparison.Ordinal) ||
                (v.Length >= 12 &&
                 lower.StartsWith("dapi", StringComparison.Ordinal) &&
                 v.IndexOfAny(new[] { '.', '-', '_', '/', ':', '+' }) < 0) ||
                (v.Length >= 20 &&
                 lower.StartsWith("eyj", StringComparison.Ordinal)))
                return "<invalid>";
            // Integration union: prefixes the lane list missed
            // (fw_/pa-/aq. and any-case aiza) plus the segment-shape
            // gate: separators do not exempt a key-shaped token
            // (JWT/ya29.*), but word/number model-id segments pass
            // (DeepSeek-R1-Distill-Qwen-32B-Instruct).
            if (lower.StartsWith("fw_", StringComparison.Ordinal) ||
                lower.StartsWith("pa-", StringComparison.Ordinal) ||
                lower.StartsWith("aq.", StringComparison.Ordinal) ||
                lower.StartsWith("aiza", StringComparison.Ordinal))
                return "<invalid>";
            if (v.Length >= 32)
            {
                if (IsUuidShape(v)) return "<invalid>";
                string[] segments = v.Split('-', '_', '/', ':', '.', '+', '@');
                int randomChunks = 0, lowerDigitChunks = 0;
                foreach (string segment in segments)
                {
                    bool up = false, low = false, dig = false;
                    foreach (char c in segment)
                    {
                        if (c >= 'A' && c <= 'Z') up = true;
                        else if (c >= 'a' && c <= 'z') low = true;
                        else if (c >= '0' && c <= '9') dig = true;
                    }
                    if (segment.Length >= 6 && up && low && dig)
                        randomChunks++;
                    else if (segment.Length >= 8 && low && dig && !up)
                        lowerDigitChunks++;
                }
                if (segments.Length == 1)
                    return "<invalid>";
                else if (randomChunks >= 2 || lowerDigitChunks >= 3)
                    return "<invalid>";
            }
            return v;
        }

        private static bool IsUuidShape(string v)
        {
            if (v.Length != 36 || v[8] != '-' || v[13] != '-' ||
                v[18] != '-' || v[23] != '-') return false;
            for (int i = 0; i < v.Length; i++)
            {
                if (i == 8 || i == 13 || i == 18 || i == 23) continue;
                char c = v[i];
                bool hex = (c >= '0' && c <= '9') ||
                    (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        /// <summary>Blank business defaults fall back to the shipped
        /// Afghan default instead of persisting an empty string the
        /// next load would show as a blank, unexplained field.</summary>
        public static string NormalizeBusinessLocale(string text)
        {
            // Single line only: raw newlines/control chars were
            // persisted and injected into prompts verbatim, where
            // a pasted multi-line value could forge prompt
            // sections. Collapse every control/line-break run to
            // one space before the length cap.
            string raw = text ?? "";
            var clean = new System.Text.StringBuilder(raw.Length);
            bool lastWasSpace = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c < ' ' || c == '\u007F' ||
                    // C1 controls (NEL U+0085 is a line break):
                    // kept verbatim they persisted/prompt-injected
                    // as invisible structure.
                    (c >= '\u0080' && c <= '\u009F') ||
                    c == '\u2028' || c == '\u2029')
                    c = ' ';
                // Bidi overrides/isolates and format marks: kept
                // verbatim they persist and inject into prompts,
                // where they can spoof displayed text / forge
                // prompt structure. Drop them entirely.
                // (ZWNJ/ZWJ stay: legitimate Persian orthography.)
                if (c == '\u200E' || c == '\u200F' ||
                    c == '\u061C' || c == '\uFEFF' ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    // Invisible format chars: ZWSP, word joiner,
                    // soft hyphen, CGJ, Mongolian vowel separator
                    // and variation selectors -- persisted and
                    // prompt-injected, they hide text/structure.
                    c == '\u200B' || c == '\u2060' ||
                    c == '\u00AD' || c == '\u034F' ||
                    c == '\u180E' ||
                    (c >= '\uFE00' && c <= '\uFE0F') ||
                    // Non-Format invisibles (same set BidiText
                    // strips): Hangul fillers, braille blank,
                    // Khmer inherent, object replacement,
                    // reserved default-ignorables and interlinear
                    // annotation anchors. A locale of only these
                    // persisted as a blank field, not the default.
                    c == '\u115F' || c == '\u1160' ||
                    c == '\u3164' || c == '\uFFA0' ||
                    c == '\u2800' || c == '\uFFFC' ||
                    c == '\u2065' ||
                    (c >= '\u17B4' && c <= '\u17B5') ||
                    (c >= '\uFFF0' && c <= '\uFFFB'))
                    continue;
                // Unicode tag chars (U+E0000-E007F) and variation
                // selectors supplement (U+E0100-E01EF): surrogate
                // pairs DB40 DC00-DDEF, the classic invisible
                // prompt-instruction encoding. Drop the pair.
                if (c == '\uDB40')
                {
                    if (i + 1 < raw.Length &&
                        raw[i + 1] >= '\uDC00' &&
                        raw[i + 1] <= '\uDDEF')
                        i++;
                    continue;
                }
                if (c == ' ' && lastWasSpace) continue;
                lastWasSpace = c == ' ';
                clean.Append(c);
            }
            string t = clean.ToString().Trim();
            if (t.Length == 0) return DefaultBusinessLocale;
            // Bounded: this string is persisted and injected into
            // prompts; an unbounded paste bloats both. Never split
            // a surrogate pair at the cap: a lone surrogate would
            // persist and inject as a broken character.
            if (t.Length <= 200) return t;
            int cut = 200;
            if (char.IsHighSurrogate(t[cut - 1])) cut--;
            return t.Substring(0, cut);
        }
    }
}
