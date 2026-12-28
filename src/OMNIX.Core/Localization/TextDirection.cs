using System;
using System.Globalization;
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
        // Closed fence, or an unclosed one still streaming in (to the
        // end of the text): a Persian answer opening with a code block
        // must not flip LTR until the closing fence arrives.
        // Four-backtick fences first (they may contain an inner
        // triple fence), then triple-backtick, then tilde fences:
        // a Persian answer opening with ~~~ or ```` code flipped
        // LTR because only exactly-three backticks were stripped.
        private static readonly Regex FencedCode = new Regex(
            "````.*?(?:````|$)|```.*?(?:```|$)|~~~+.*?(?:~~~+|$)",
            RegexOptions.Compiled | RegexOptions.Singleline);
        // Same-line, length-bounded, and no strong-RTL letters inside:
        // a stray backtick in prose must not pair with a later code
        // span's opener and delete the Persian text between them
        // (plausible mid-stream). Real inline code is an LTR island;
        // a span carrying Persian prose is prose, not code.
        private static readonly Regex InlineCode = new Regex(
            "`[^`\n\u0590-\u08FF\uFB1D-\uFDFF\uFE70-\uFEFC]{1,2000}`",
            RegexOptions.Compiled);
        // Linear-time URL/e-mail removal. The previous pattern
        // "(https?://|www\.)\S+|\S+@\S+\.\S+" backtracks quadratically on
        // a long unbroken token with no '@' (base64, minified code, a
        // streamed answer still arriving): the engine retries at every
        // offset and \S+ rescans to the token end each time. IsRtl runs
        // per streaming chunk on the full growing text, so a 51,200-char
        // token cost ~44 billion regex steps and froze the pane (and the
        // WPF startup regression) for minutes. Attempts now start only
        // at a token boundary (start, whitespace, or an opening
        // delimiter, so "(https://...)" still counts), the e-mail local
        // part cannot cross '@' and both e-mail parts are length-bounded
        // (RFC local-part/domain maxima), so every attempt is bounded
        // and the whole scan is O(n).
        private static readonly Regex UrlOrEmail = new Regex(
            // ':'/'='/Persian punctuation and quote/brace
            // predecessors («https://…» is the standard
            // Persian quote; it flipped prose LTR) allowed: Dari
            // typing glues "نشانی:https://…" with no space, and the
            // URL must still be removed instead of outvoting prose.
            @"(?<![^\s(\[<""'*:=\u060C\u061B\u061F\u00AB\u00BB\u201C\u201D\u2018\u2019{}|\u2014\u2013-])(?:(?:(?:https?|ftp|file)://|www\.|mailto:|tel:)\S+|[^\s@]{1,64}@[^\s@]{1,255}\.[^\s@]\S*)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // The block ranges below also contain digits, punctuation
        // and combining marks; only Letter categories are strong.
        private static bool IsLetter(char c)
        {
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
            return cat == UnicodeCategory.UppercaseLetter ||
                   cat == UnicodeCategory.LowercaseLetter ||
                   cat == UnicodeCategory.TitlecaseLetter ||
                   cat == UnicodeCategory.ModifierLetter ||
                   cat == UnicodeCategory.OtherLetter ||
                   // The shipped host is .NET Framework, whose
                   // category tables are Unicode 8.0: scripts added
                   // later (Adlam, Marchen, Cyrillic Ext-C, Arabic
                   // Ext-B, Latin Ext-G...) are Cn there, so the
                   // curated ranges below never voted in the real
                   // pane while modern-.NET tests passed. Inside a
                   // curated script range an unassigned code point
                   // is a letter of that script on the host; its
                   // digits/marks keep their own categories and
                   // still do not vote.
                   cat == UnicodeCategory.OtherNotAssigned;
        }

        /// <summary>True for a strong RTL letter (Persian/Arabic script,
        /// excluding digits, punctuation and combining marks).</summary>
        public static bool IsStrongRtl(char c)
        {
            // U+0640 tatweel is a modifier letter (stretch), not a
            // strong letter: a draft starting with it must not flip.
            if (c == '\u0640') return false;
            return IsLetter(c) && (
                   (c >= '\u0591' && c <= '\u05F2') ||   // Hebrew
                   (c >= '\u0620' && c <= '\u064A') ||   // Arabic (incl. U+0620 Kashmiri Yeh)
                   (c >= '\u066E' && c <= '\u06D5') ||   // incl. Persian پ چ گ ژ
                   (c >= '\u06E5' && c <= '\u06E6') ||
                   (c >= '\u06EE' && c <= '\u06EF') ||
                   (c >= '\u06FA' && c <= '\u06FC') ||
                   c == '\u06FF' ||
                   (c >= '\u0700' && c <= '\u074F') ||   // Syriac
                   (c >= '\u0800' && c <= '\u089F') ||   // Samaritan/Mandaic/Syriac suppl./Arabic Ext-B
                   (c >= '\u0750' && c <= '\u077F') ||   // Arabic Supplement
                   (c >= '\u0780' && c <= '\u07BF') ||   // Thaana (Dhivehi)
                   (c >= '\u07C0' && c <= '\u07FF') ||   // NKo
                   (c >= '\u08A0' && c <= '\u08FF') ||   // Arabic Extended-A
                   (c >= '\uFB1D' && c <= '\uFB4F') ||   // Hebrew presentation
                   (c >= '\uFB50' && c <= '\uFBC1') ||   // presentation forms
                   (c >= '\uFBD3' && c <= '\uFD3F') ||
                   (c >= '\uFD50' && c <= '\uFD8F') ||   // presentation ligatures
                   (c >= '\uFD92' && c <= '\uFDC7') ||
                   (c >= '\uFDF0' && c <= '\uFDFB') ||
                   (c >= '\uFE70' && c <= '\uFEFC'));
        }

        /// <summary>True for a strong LTR letter (Latin incl. extended).</summary>
        public static bool IsStrongLtr(char c)
        {
            // Not Latin-only: a Russian/Greek/Chinese answer in a
            // Persian UI previously had NO strong LTR letters, so it
            // fell back to the UI direction and rendered RTL.
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                return true;
            // Circled Latin is So, not a Letter category:
            // it voted for no direction at all.
            if (c >= '\u249C' && c <= '\u24E9') return true;
            // Modifier tone letters are Sk, not Letter
            // category (ui0837d27): same special case.
            if (c >= '\uA700' && c <= '\uA71F') return true;
            // Circled katakana is So, not a Letter
            // category (ui0937d27): same special case.
            if (c >= '\u32D0' && c <= '\u32FE') return true;
            // Parenthesized/circled ideographs and
            // squared katakana/ideograph/Latin words
            // are So too (ui1007d27): no vote before.
            // (Circled numbers U+32B1-BF stay neutral.)
            if ((c >= '\u3200' && c <= '\u32B0') ||
                (c >= '\u3300' && c <= '\u33FF')) return true;
            return IsLetter(c) && (
                   (c >= '\u00C0' && c <= '\u024F' && c != '\u00D7' && c != '\u00F7') ||
                   (c >= '\u0370' && c <= '\u03FF') ||   // Greek
                   (c >= '\u0400' && c <= '\u04FF') ||   // Cyrillic
                   (c >= '\u0530' && c <= '\u058F') ||   // Armenian
                   (c >= '\u10A0' && c <= '\u10FF') ||   // Georgian
                   (c >= '\u0900' && c <= '\u097F') ||   // Devanagari
                   (c >= '\u0980' && c <= '\u09FF') ||   // Bengali
                   (c >= '\u0A00' && c <= '\u0A7F') ||   // Gurmukhi (Punjabi)
                   (c >= '\u0A80' && c <= '\u0AFF') ||   // Gujarati
                   (c >= '\u0B00' && c <= '\u0B7F') ||   // Oriya
                   (c >= '\u0B80' && c <= '\u0BFF') ||   // Tamil
                   (c >= '\u0C00' && c <= '\u0C7F') ||   // Telugu
                   (c >= '\u0C80' && c <= '\u0CFF') ||   // Kannada
                   (c >= '\u0D00' && c <= '\u0D7F') ||   // Malayalam
                   (c >= '\u0E00' && c <= '\u0E7F') ||   // Thai
                   (c >= '\u1000' && c <= '\u109F') ||   // Myanmar
                   (c >= '\u1200' && c <= '\u137F') ||   // Ethiopic
                   (c >= '\u1780' && c <= '\u17FF') ||   // Khmer
                   (c >= '\u0D80' && c <= '\u0DFF') ||   // Sinhala
                   (c >= '\u0E80' && c <= '\u0EFF') ||   // Lao
                   (c >= '\u0F00' && c <= '\u0FFF') ||   // Tibetan
                   (c >= '\u1E00' && c <= '\u1EFF') ||   // Latin Ext. Additional (Vietnamese)
                   (c >= '\u1F00' && c <= '\u1FFF') ||   // Greek Extended (polytonic)
                   (c >= '\u0500' && c <= '\u052F') ||   // Cyrillic Supplement
                   (c >= '\u2C80' && c <= '\u2CFF') ||   // Coptic
                   (c >= '\u2D30' && c <= '\u2D7F') ||   // Tifinagh (LTR)
                   (c >= '\u3105' && c <= '\u312F') ||   // Bopomofo
                   (c >= '\u3400' && c <= '\u4DBF') ||   // CJK Ext-A
                   (c >= '\u13A0' && c <= '\u13FF') ||   // Cherokee
                   (c >= '\uFF21' && c <= '\uFF5A') ||   // fullwidth Latin
                   (c >= '\u4E00' && c <= '\u9FFF') ||   // CJK
                   (c >= '\u3040' && c <= '\u30FF') ||   // Hiragana/Katakana
                   (c >= '\u1100' && c <= '\u11FF') ||   // Hangul Jamo
                   (c >= '\u1400' && c <= '\u167F') ||   // Canadian Aboriginal
                   (c >= '\u1680' && c <= '\u169F') ||   // Ogham
                   (c >= '\u16A0' && c <= '\u16FF') ||   // Runic
                   (c >= '\u1700' && c <= '\u177F') ||   // Tagalog/Hanunoo/Buhid/Tagbanwa
                   (c >= '\u1800' && c <= '\u18AF') ||   // Mongolian
                   (c >= '\u18B0' && c <= '\u18FF') ||   // Canadian Aboriginal Ext.
                   (c >= '\u1A00' && c <= '\u1AFF') ||   // Buginese/Tai Tham
                   (c >= '\u1B00' && c <= '\u1B7F') ||   // Balinese
                   (c >= '\u1B80' && c <= '\u1BBF') ||   // Sundanese
                   (c >= '\u1BC0' && c <= '\u1BFF') ||   // Batak
                   (c >= '\u1C00' && c <= '\u1C4F') ||   // Lepcha
                   (c >= '\u1C50' && c <= '\u1C7F') ||   // Ol Chiki
                   (c >= '\uA000' && c <= '\uA4CF') ||   // Yi / Lisu
                   (c >= '\uA500' && c <= '\uA63F') ||   // Vai
                   (c >= '\uA640' && c <= '\uA69F') ||   // Cyrillic Ext-B
                   (c >= '\uA6A0' && c <= '\uA6FF') ||   // Bamum
                   (c >= '\uA800' && c <= '\uA82F') ||   // Syloti Nagri
                   (c >= '\uA880' && c <= '\uA8DF') ||   // Saurashtra
                   (c >= '\uA900' && c <= '\uA92F') ||   // Kayah Li
                   (c >= '\uA930' && c <= '\uA95F') ||   // Rejang
                   (c >= '\uA960' && c <= '\uA97F') ||   // Hangul Jamo Ext-A
                   (c >= '\uA980' && c <= '\uA9DF') ||   // Javanese
                   (c >= '\uAA00' && c <= '\uAA5F') ||   // Cham
                   (c >= '\uAA80' && c <= '\uAADF') ||   // Tai Viet
                   (c >= '\uD7B0' && c <= '\uD7FF') ||   // Hangul Jamo Ext-B
                   (c >= '\u2E80' && c <= '\u2FDF') ||   // CJK radicals
                   (c >= '\uA8E0' && c <= '\uA8FF') ||   // Devanagari Ext-A
                   (c >= '\uABC0' && c <= '\uABFF') ||   // Meetei Mayek
                   (c >= '\uFF66' && c <= '\uFF9D') ||   // halfwidth Katakana
                   (c >= '\uFFA0' && c <= '\uFFDC') ||   // halfwidth Hangul
                   (c >= '\u0250' && c <= '\u02AF') ||   // IPA Extensions
                   (c >= '\u1D00' && c <= '\u1D7F') ||   // Phonetic Ext. (small caps)
                   (c >= '\u1C80' && c <= '\u1C8F') ||   // Cyrillic Ext-C
                   (c >= '\u2C00' && c <= '\u2C5F') ||   // Glagolitic
                   (c >= '\uA720' && c <= '\uA7FF') ||   // Latin Ext-D
                   (c >= '\uAB30' && c <= '\uAB6F') ||   // Latin Ext-E
                   c == '\u00AA' || c == '\u00BA' || c == '\u00B5' ||
                   (c >= '\u02B0' && c <= '\u02FF') ||   // spacing modifier letters
                   (c >= '\u1D80' && c <= '\u1DBF') ||   // phonetic ext. supplement
                   (c >= '\u1380' && c <= '\u139F') ||   // Ethiopic Supplement
                   (c >= '\u1900' && c <= '\u194F') ||   // Limbu
                   (c >= '\u1950' && c <= '\u197F') ||   // Tai Le
                   (c >= '\u1980' && c <= '\u19CF') ||   // New Tai Lue
                   (c >= '\u1C90' && c <= '\u1CBF') ||   // Georgian Extended (Mtavruli)
                   (c >= '\u2C60' && c <= '\u2C7F') ||   // Latin Ext-C
                   (c >= '\u2D00' && c <= '\u2D2F') ||   // Georgian Supplement
                   (c >= '\u2D80' && c <= '\u2DDF') ||   // Ethiopic Extended
                   (c >= '\u3131' && c <= '\u318E') ||   // Hangul Compatibility
                   (c >= '\u31A0' && c <= '\u31BF') ||   // Bopomofo Extended
                   (c >= '\u31F0' && c <= '\u31FF') ||   // Katakana Phonetic Ext.
                   (c >= '\uA4D0' && c <= '\uA4FF') ||   // Lisu (range above ended before it)
                   (c >= '\uA9E0' && c <= '\uA9FF') ||   // Myanmar Extended-B
                   (c >= '\uAA60' && c <= '\uAA7F') ||   // Myanmar Extended-A
                   (c >= '\uAAE0' && c <= '\uAAFF') ||   // Meetei Mayek Extended
                   (c >= '\uAB00' && c <= '\uAB2F') ||   // Ethiopic Extended-A
                   (c >= '\uAB70' && c <= '\uABBF') ||   // Cherokee lowercase (modern orthography)
                   (c >= '\uF900' && c <= '\uFAFF') ||   // CJK Compatibility Ideographs
                   (c >= '\u2100' && c <= '\u214F') ||   // Letterlike (real/ell/alef, ui0907d27)
                   (c >= '\uFB00' && c <= '\uFB06') ||   // Latin ligatures
                   (c >= '\uFB13' && c <= '\uFB17') ||   // Armenian ligatures
                   (c >= '\uAC00' && c <= '\uD7AF'));    // Hangul
        }

        /// <summary>
        /// Direction of the first strong letter, or null when the text
        /// has none yet (empty / digits / punctuation only) so callers
        /// can keep inheriting the UI language instead of guessing.
        /// </summary>
        // Supplementary-plane RTL scripts: the char API above can
        // never see them (surrogate halves are not letters), so a
        // pure Adlam / Hanifi Rohingya / Old Hungarian answer
        // rendered LTR in an English UI. Ranges are Unicode RTL
        // scripts (bidi class R/AL) above U+FFFF; the letter
        // category check in the scans excludes their digits/marks.
        private static bool IsRtlScriptCodePoint(int cp)
        {
            return (cp >= 0x10840 && cp <= 0x1089F) ||  // Imperial Aramaic/Palmyrene/Nabataean
                   (cp >= 0x108E0 && cp <= 0x108FF) ||  // Hatran
                   (cp >= 0x10900 && cp <= 0x1091F) ||  // Phoenician
                   (cp >= 0x10A00 && cp <= 0x10A5F) ||  // Kharoshthi
                   (cp >= 0x10A60 && cp <= 0x10A9F) ||  // Old South/North Arabian
                   (cp >= 0x10AC0 && cp <= 0x10AFF) ||  // Manichaean
                   (cp >= 0x10B00 && cp <= 0x10B3F) ||  // Avestan
                   (cp >= 0x10B40 && cp <= 0x10B7F) ||  // Inscriptional Parthian/Pahlavi
                   (cp >= 0x10B80 && cp <= 0x10BAF) ||  // Psalter Pahlavi
                   (cp >= 0x10C00 && cp <= 0x10C4F) ||  // Old Turkic
                   (cp >= 0x10C80 && cp <= 0x10CFF) ||  // Old Hungarian
                   (cp >= 0x10D00 && cp <= 0x10D8F) ||  // Hanifi Rohingya
                   (cp >= 0x10E80 && cp <= 0x10EBF) ||  // Yezidi
                   (cp >= 0x10EFD && cp <= 0x10EFF) ||  // Arabic Extended-C
                   (cp >= 0x10F00 && cp <= 0x10F6F) ||  // Old Sogdian/Sogdian
                   (cp >= 0x10F70 && cp <= 0x10FAF) ||  // Old Uyghur
                   (cp >= 0x10FB0 && cp <= 0x10FFF) ||  // Chorasmian/Elymaic
                   (cp >= 0x11900 && cp <= 0x1195F) ||  // Dives Akuru (RTL Indic)
                   (cp >= 0x11C70 && cp <= 0x11CBF) ||  // Marchen (RTL Indic)
                   (cp >= 0x1E800 && cp <= 0x1E8DF) ||  // Mende Kikakui
                   (cp >= 0x10800 && cp <= 0x1083F) ||  // Cypriot (bidi R)
                   (cp >= 0x10920 && cp <= 0x1093F) ||  // Lydian (bidi R)
                   (cp >= 0x10980 && cp <= 0x109FF) ||  // Meroitic (bidi R)
                   (cp >= 0x1E900 && cp <= 0x1E95F) ||  // Adlam
                   (cp >= 0x1EE00 && cp <= 0x1EEFF);    // Arabic Mathematical
        }

        // Supplementary-plane LTR scripts (bidi class L above
        // U+FFFF): only the RTL side was handled, so a Deseret /
        // Old Italic / CJK Ext-B answer had no strong letter and
        // fell back to the Persian UI direction. Indic blocks in
        // 11000-11FFF are LTR except Dives Akuru (11900) and
        // Marchen (11C70), which are RTL and excluded.
        private static bool IsLtrScriptCodePoint(int cp)
        {
            return (cp >= 0x10000 && cp <= 0x102FF) ||  // Linear B/Lycian/Carian (ui0837d27)
                   (cp >= 0x1AFF0 && cp <= 0x1AFFF) ||  // Kana Extended-B
                   (cp >= 0x1E100 && cp <= 0x1E2FF) ||  // Nyiakeng/Toto/Wancho
                   (cp >= 0x16100 && cp <= 0x1613F) ||  // Gurung Khema (ui0907d27)
                   (cp >= 0x103A0 && cp <= 0x103DF) ||  // Old Persian (ui0937d27)
                   (cp >= 0x13460 && cp <= 0x143FF) ||  // Egyptian Hieroglyphs Ext. (ui0937d27)
                   (cp >= 0x1E5D0 && cp <= 0x1E5FF) ||  // Ol Onal
                   (cp >= 0x10300 && cp <= 0x1034F) ||  // Old Italic/Gothic
                   (cp >= 0x10350 && cp <= 0x1037F) ||  // Old Permic
                   (cp >= 0x1BC00 && cp <= 0x1BC9F) ||  // Duployan
                   (cp >= 0x1DF00 && cp <= 0x1DFFF) ||  // Latin Ext-G
                   (cp >= 0x10380 && cp <= 0x1039F) ||  // Ugaritic
                   (cp >= 0x10400 && cp <= 0x104FF) ||  // Deseret/Shavian/Osmanya
                   (cp >= 0x10500 && cp <= 0x105FF) ||  // Elbasan/Caucasian Albanian/Vithkuqi
                   (cp >= 0x10600 && cp <= 0x107FF) ||  // Linear A / Latin Ext-F
                   (cp >= 0x11000 && cp <= 0x118FF) ||  // Indic (Brahmi..Ahom)
                   (cp >= 0x119A0 && cp <= 0x11BFF) ||  // Nandinagari..Devanagari Ext-A
                   (cp >= 0x11C00 && cp <= 0x11C6F) ||  // Bhaiksuki
                   (cp >= 0x11D00 && cp <= 0x11FFF) ||  // Masaram..Kawi
                   (cp >= 0x12000 && cp <= 0x124FF) ||  // Cuneiform
                   (cp >= 0x13000 && cp <= 0x134FF) ||  // Egyptian Hieroglyphs
                   (cp >= 0x14400 && cp <= 0x1467F) ||  // Anatolian Hieroglyphs
                   (cp >= 0x16800 && cp <= 0x16FFF) ||  // Bamum/Mro/Bassa/Pahawh/Medefaidrin/Miao
                   (cp >= 0x17000 && cp <= 0x18DFF) ||  // Tangut/Khitan/Nushu
                   (cp >= 0x1B000 && cp <= 0x1B2FF) ||  // Kana Supplement
                   (cp >= 0x1D400 && cp <= 0x1D7FF) ||  // Math alphanumeric
                   (cp >= 0x1E030 && cp <= 0x1E08F) ||  // Cyrillic Ext-D
                   (cp >= 0x1E4D0 && cp <= 0x1E4FF) ||  // Nag Mundari
                   (cp >= 0x1E7E0 && cp <= 0x1E7FF) ||  // Ethiopic Ext-B
                   (cp >= 0x20000 && cp <= 0x2FA1F) ||  // CJK Ext-B..Compat
                   (cp >= 0x30000 && cp <= 0x323AF);    // CJK Ext-G/H
        }

        // Astral enclosed Latin is So, not a Letter
        // category: parenthesized (1F110-12D), squared
        // (1F130-149), negative circled/squared
        // (1F150-169, 1F170-189) and squared words
        // (1F191-19A) voted for nothing (ui1007d27;
        // regional indicators 1F1E6+ stay neutral).
        private static bool IsEnclosedLatinCodePoint(int cp)
        {
            return (cp >= 0x1F100 && cp <= 0x1F12D) ||
                   (cp >= 0x1F130 && cp <= 0x1F169) ||
                   (cp >= 0x1F170 && cp <= 0x1F189) ||
                   (cp >= 0x1F191 && cp <= 0x1F19A);
        }

        private static bool IsLetterAt(string text, int i)
        {
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(text, i);
            return cat == UnicodeCategory.UppercaseLetter ||
                   cat == UnicodeCategory.LowercaseLetter ||
                   cat == UnicodeCategory.TitlecaseLetter ||
                   cat == UnicodeCategory.ModifierLetter ||
                   cat == UnicodeCategory.OtherLetter ||
                   // Same net48 Unicode-8.0 Cn gate as IsLetter:
                   // supplementary post-U8 scripts must vote on
                   // the shipped host too.
                   cat == UnicodeCategory.OtherNotAssigned;
        }

        public static bool? FirstStrongIsRtl(string text)
        {
            return FirstStrongIsRtl(text, 0);
        }

        private static bool? FirstStrongIsRtl(string text, int start)
        {
            if (string.IsNullOrEmpty(text)) return null;
            // Bounded scan: IsRtl falls through here with the FULL
            // streamed answer when its capped prefix has no strong
            // letter, so an uncapped scan made every chunk O(n) --
            // O(n^2) over a long digits/code-only answer. A first
            // strong letter past 20k neutrals does not decide the
            // paragraph direction in practice; fallback applies.
            int limit = Math.Min(text.Length, start + 20000);
            for (int i = start; i < limit; i++)
            {
                if (char.IsHighSurrogate(text[i]) &&
                    i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    int cp = char.ConvertToUtf32(text[i], text[i + 1]);
                    if (IsEnclosedLatinCodePoint(cp))
                        return false;
                    if (IsLetterAt(text, i))
                    {
                        if (IsRtlScriptCodePoint(cp)) return true;
                        if (IsLtrScriptCodePoint(cp)) return false;
                    }
                    i++;
                    continue;
                }
                if (IsStrongRtl(text[i])) return true;
                if (IsStrongLtr(text[i])) return false;
            }
            return null;
        }

        /// <summary>First strong letter of the PROSE (code/URL
        /// islands stripped, like IsRtl): the composer used the raw
        /// first-strong scan, so a draft opening with `code` or a
        /// URL flipped LTR while typing and the sent bubble (which
        /// strips islands) rendered RTL.</summary>
        public static bool? FirstStrongIsRtlProse(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string prose = text;
            if (prose.IndexOf('`') >= 0 || prose.IndexOf("~~~") >= 0)
                prose = InlineCode.Replace(FencedCode.Replace(prose, " "), " ");
            if (prose.IndexOf('@') >= 0
                || prose.IndexOf("http", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("www.", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("ftp://", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("file://", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("mailto:", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("tel:", StringComparison.OrdinalIgnoreCase) >= 0)
                prose = UrlOrEmail.Replace(prose, " ");
            return FirstStrongIsRtl(prose);
        }

        /// <summary>
        /// Majority direction of the prose (code/URLs excluded). Ties and
        /// no-strong-letter text fall back to the first strong letter,
        /// then to <paramref name="fallbackRtl"/> (the UI language).
        /// </summary>
        public static bool IsRtl(string text, bool fallbackRtl)
        {
            if (string.IsNullOrEmpty(text)) return fallbackRtl;
            // Cap before the regex scans: streaming calls this per
            // flush on the whole answer, so an uncapped regex scan
            // made rendering O(n^2) in answer length. Direction is a
            // majority vote over the first 2000 prose chars anyway;
            // a capped prefix with no strong letter (20k '@'s) falls
            // through to a cheap first-strong char scan of the rest.
            string fullText = text;
            if (text.Length > 8000) text = text.Substring(0, 8000);
            // Exact fast paths: the code patterns cannot match without a
            // backtick, and UrlOrEmail cannot match without '@', "http"
            // or "www." — skipping the regex scans keeps the per-chunk
            // streaming call linear with a tiny constant on plain prose.
            string prose = text;
            if (prose.IndexOf('`') >= 0 || prose.IndexOf("~~~") >= 0)
                prose = InlineCode.Replace(FencedCode.Replace(prose, " "), " ");
            if (prose.IndexOf('@') >= 0
                || prose.IndexOf("http", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("www.", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("ftp://", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("file://", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("mailto:", StringComparison.OrdinalIgnoreCase) >= 0
                || prose.IndexOf("tel:", StringComparison.OrdinalIgnoreCase) >= 0)
                prose = UrlOrEmail.Replace(prose, " ");
            int rtl = 0, ltr = 0;
            int limit = Math.Min(prose.Length, 2000);
            for (int i = 0; i < limit; i++)
            {
                if (char.IsHighSurrogate(prose[i]) &&
                    i + 1 < prose.Length && char.IsLowSurrogate(prose[i + 1]))
                {
                    int cp = char.ConvertToUtf32(prose[i], prose[i + 1]);
                    // ui1007d27: majority loop never counted
                    // astral enclosed Latin (FirstStrong did),
                    // so 2 squared + 1 Persian rendered RTL.
                    if (IsEnclosedLatinCodePoint(cp)) ltr++;
                    else if (IsLetterAt(prose, i))
                    {
                        if (IsRtlScriptCodePoint(cp)) rtl++;
                        else if (IsLtrScriptCodePoint(cp)) ltr++;
                    }
                    i++;
                    continue;
                }
                if (IsStrongRtl(prose[i])) rtl++;
                else if (IsStrongLtr(prose[i])) ltr++;
            }
            if (rtl != ltr) return rtl > ltr;
            bool? first = FirstStrongIsRtl(prose);
            if (!first.HasValue && fullText.Length > text.Length)
            {
                // Scan the REMAINDER, not the whole text again:
                // FirstStrongIsRtl caps at 20k, so rescanning from
                // 0 never reached a first strong letter past 20k
                // neutrals (20k '@' + " hello" stayed RTL in a fa
                // pane). But the remainder must not be RAW: a
                // Persian answer after a >8k code fence hit the
                // English code at the cap and flipped LTR, and a
                // URL island in the remainder outvoted the prose.
                first = FirstStrongInRemainder(fullText, text);
            }
            return first.HasValue ? first.Value : fallbackRtl;
        }

        private static int CountOccurrences(string text, string marker)
        {
            int count = 0, at = 0;
            while ((at = text.IndexOf(marker, at,
                        StringComparison.Ordinal)) >= 0)
            {
                count++;
                at += marker.Length;
            }
            return count;
        }

        // Bounded windows over the remainder past the 8k cap,
        // carrying fence state across the cap and stripping
        // code/URL islands exactly like the capped prose scan.
        private static bool? FirstStrongInRemainder(
            string fullText, string cappedPrefix)
        {
            string fenceMarker =
                CountOccurrences(cappedPrefix, "```") % 2 == 1
                    ? "```"
                    : CountOccurrences(cappedPrefix, "~~~") % 2 == 1
                        ? "~~~" : null;
            int pos = cappedPrefix.Length;
            int scanned = 0;
            while (pos < fullText.Length && scanned < 64000)
            {
                int windowLength = Math.Min(8000,
                    fullText.Length - pos);
                string window = fullText.Substring(pos, windowLength);
                scanned += windowLength;
                if (fenceMarker != null)
                {
                    int close = window.IndexOf(fenceMarker,
                        StringComparison.Ordinal);
                    if (close < 0)
                    {
                        pos += windowLength;
                        continue;
                    }
                    pos += close + fenceMarker.Length;
                    fenceMarker = null;
                    continue;
                }
                string prose = window;
                if (prose.IndexOf('`') >= 0 ||
                    prose.IndexOf("~~~") >= 0)
                    prose = InlineCode.Replace(
                        FencedCode.Replace(prose, " "), " ");
                if (prose.IndexOf('@') >= 0
                    || prose.IndexOf("http",
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || prose.IndexOf("www.",
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || prose.IndexOf("ftp://",
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || prose.IndexOf("file://",
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || prose.IndexOf("mailto:",
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || prose.IndexOf("tel:",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    prose = UrlOrEmail.Replace(prose, " ");
                bool? first = FirstStrongIsRtl(prose);
                if (first.HasValue) return first;
                if (CountOccurrences(window, "```") % 2 == 1)
                    fenceMarker = "```";
                else if (CountOccurrences(window, "~~~") % 2 == 1)
                    fenceMarker = "~~~";
                pos += windowLength;
            }
            return null;
        }
    }
}
