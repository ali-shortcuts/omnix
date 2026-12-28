using System;

namespace OMNIX.Core.Localization
{
    /// <summary>
    /// Pure fa/en language-tag normalization (no WPF), the single
    /// source of truth shared by Strings (WPF dictionaries) and
    /// ActivityLabels (pure, unit-tested on Linux) so every surface
    /// agrees on what counts as Persian: "dari", " fa" and "fa-AF"
    /// are Persian; "false" and "performance" are not.
    /// </summary>
    public static class LanguageTag
    {
        public const string English = "en";
        public const string Persian = "fa";

        public static string Normalize(string language)
        {
            // Accept culture forms ("fa-AF", "fa_IR") as well as the bare
            // "fa" the settings store, so a language tag coming from
            // Windows/Office culture info cannot silently fall to English.
            // Invisible marks an imported settings file carries (BOM,
            // RLM/LRM/ALM, bidi embeddings/isolates, ZWSP/ZWNJ/ZWJ)
            // are not whitespace, so Trim left them and a wrapped
            // "fa" silently fell back to English.
            // FormKC folds presentation-form spellings of
            // فارسی and decorated Latin to plain letters
            // before matching.
            string raw = (language ?? "").Normalize(
                System.Text.NormalizationForm.FormKC);
            var cleaned = new System.Text.StringBuilder(raw.Length);
            for (int ri = 0; ri < raw.Length; ri++)
            {
                char c = raw[ri];
                // Decorated Latin an imported settings file can
                // carry (math alphanumeric 𝐟𝐚/𝖿𝖺/𝓯𝓪, squared
                // 🄵🄰): surrogate pairs fold to the plain letter
                // so a Persian tag is not silently English. The
                // math blocks are 13 consecutive A-Z/a-z alphabets.
                if (char.IsHighSurrogate(c) &&
                    ri + 1 < raw.Length &&
                    char.IsLowSurrogate(raw[ri + 1]))
                {
                    int cp = char.ConvertToUtf32(c, raw[ri + 1]);
                    char folded = '\0';
                    if (cp >= 0x1D400 && cp <= 0x1D6A3)
                    {
                        int idx = (cp - 0x1D400) % 52;
                        folded = idx < 26
                            ? (char)('A' + idx)
                            : (char)('a' + idx - 26);
                    }
                    else if (cp >= 0x1F1E6 && cp <= 0x1F1FF)
                        // Regional indicators (flag letters):
                        // the fa flag pair is still "fa".
                        folded = (char)('A' + (cp - 0x1F1E6));
                    else if ((cp >= 0x1F130 && cp <= 0x1F149) ||
                             (cp >= 0x1F150 && cp <= 0x1F169) ||
                             (cp >= 0x1F170 && cp <= 0x1F189))
                        folded = (char)('A' + (cp & 0xFF) -
                            (cp >= 0x1F170 ? 0x70 :
                             cp >= 0x1F150 ? 0x50 : 0x30));
                    if (folded != '\0')
                    {
                        cleaned.Append(folded);
                        ri++;
                        continue;
                    }
                }
                // Any Unicode whitespace is a subtag separator
                // like the ASCII space ("fa\tAF" from a TSV
                // import, "fa\u00A0AF", "fa\u2003AF"): stripping
                // tab/newline as controls joined the tag into
                // "faAF" and it fell back to English.
                if (char.IsWhiteSpace(c))
                {
                    cleaned.Append(' ');
                    continue;
                }
                if (c == '\uFEFF' || c == '\u200B' || c == '\u200C' ||
                    c == '\u200D' || c == '\u200E' || c == '\u200F' ||
                    c == '\u061C' || c == '\u2060' || c == '\u00AD' ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    // Variation selectors and C0/C1 controls an
                    // imported file carries ("fa\uFE0F", a NUL
                    // from a fixed-width field): Trim kept them
                    // and the tag fell back to English.
                    (c >= '\uFE00' && c <= '\uFE0F') ||
                    // Tatweel and Arabic vowel/Quranic marks a
                    // native spelling can carry: they decorate
                    // the word, they are not another language.
                    c == '\u0640' ||
                    (c >= '\u064B' && c <= '\u065F') ||
                    c == '\u0670' ||
                    (c >= '\u06D6' && c <= '\u06DC') ||
                    (c >= '\u06DF' && c <= '\u06E4') ||
                    (c >= '\u06E7' && c <= '\u06E8') ||
                    (c >= '\u06EA' && c <= '\u06ED') ||
                    (c >= '\u0300' && c <= '\u036F') ||
                    c < ' ' || (c >= '\u007F' && c <= '\u009F'))
                    continue;
                // Fullwidth forms an imported settings file can
                // carry ("ｆａ", "ＦＡ－ＡＦ"): fold to ASCII so a
                // Persian tag is not silently English.
                char ch = c;
                // FormKC turns parenthesized letters into
                // "(f)(a)"; a language tag never legitimately
                // carries parentheses.
                if (ch == '(' || ch == ')') continue;
                if (ch >= '\uFF21' && ch <= '\uFF5A')
                    ch = (char)(ch - 0xFEE0);
                else if (ch == '\uFF0D') ch = '-';
                // Circled / parenthesized Latin (ⓕⓐ, ⒡⒜).
                else if (ch >= '\u24B6' && ch <= '\u24CF')
                    ch = (char)('A' + (ch - '\u24B6'));
                else if (ch >= '\u24D0' && ch <= '\u24E9')
                    ch = (char)('a' + (ch - '\u24D0'));
                else if (ch >= '\u249C' && ch <= '\u24B5')
                    ch = (char)('a' + (ch - '\u249C'));
                // Accented transliteration (farsi/dari with
                // acute/grave/umlaut) folds to the plain letter.
                else if ((ch >= '\u00C0' && ch <= '\u00C5') ||
                         (ch >= '\u00E0' && ch <= '\u00E5')) ch = 'a';
                else if ((ch >= '\u00C8' && ch <= '\u00CB') ||
                         (ch >= '\u00E8' && ch <= '\u00EB')) ch = 'e';
                else if ((ch >= '\u00CC' && ch <= '\u00CF') ||
                         (ch >= '\u00EC' && ch <= '\u00EF')) ch = 'i';
                else if ((ch >= '\u00D2' && ch <= '\u00D6') ||
                         (ch >= '\u00F2' && ch <= '\u00F6')) ch = 'o';
                else if ((ch >= '\u00D9' && ch <= '\u00DC') ||
                         (ch >= '\u00F9' && ch <= '\u00FC')) ch = 'u';
                // Macron transliteration (farsi/dari with
                // macrons) and small-caps Latin fold to plain.
                else if (ch == '\u0100' || ch == '\u0101') ch = 'a';
                else if (ch == '\u0112' || ch == '\u0113') ch = 'e';
                else if (ch == '\u012A' || ch == '\u012B') ch = 'i';
                else if (ch == '\u014C' || ch == '\u014D') ch = 'o';
                else if (ch == '\u016A' || ch == '\u016B') ch = 'u';
                else if (SmallCap(ch) != '\0') ch = SmallCap(ch);
                // Superscript modifier letters (the decorated
                // fa/prs/dari a pasted tag can carry).
                else if (ModifierLetter(ch) != '\0')
                    ch = ModifierLetter(ch);
                cleaned.Append(ch);
            }
            string tag = cleaned.ToString().Trim();
            // Quoted/bracketed tags an imported settings file
            // carries ("\"fa\"", "'fa-AF'", curly quotes,
            // guillemets, "[prs]") are still the tag inside:
            // quotes are never part of a language tag.
            const string wrappers =
                "\"'\u201C\u201D\u2018\u2019\u00AB\u00BB" +
                "\u2039\u203A[](){}<>,;:";
            tag = tag.Trim().Trim(wrappers.ToCharArray()).Trim();
            // Accept-Language lists ("fa-AF,fa;q=0.9,en;q=0.8"):
            // the highest quality weight wins (ties keep the
            // earliest entry), and q=0 means "not acceptable",
            // never the chosen language. Taking the first entry
            // unconditionally chose English for
            // "en;q=0.8,fa;q=0.9" and Persian for "fa;q=0".
            if (tag.IndexOfAny(new[] { ';', ',' }) >= 0)
            {
                string best = null;
                double bestQ = 0;
                foreach (string entry in tag.Split(','))
                {
                    string[] parts = entry.Split(';');
                    string candidate = parts[0].Trim()
                        .Trim(wrappers.ToCharArray()).Trim();
                    if (candidate.Length == 0) continue;
                    // Negotiate only among the languages the UI
                    // actually has: an unsupported highest-q
                    // entry ("de;q=1,fa;q=0.9") used to win and
                    // then fall back to English, hiding the
                    // supported Persian the user also accepted.
                    // "*" is any language, i.e. the English
                    // default at its stated weight.
                    if (candidate == "*") candidate = English;
                    else if (Normalize(candidate) != Persian &&
                             !IsEnglishTag(candidate))
                        continue;
                    double q = 1.0;
                    for (int pi = 1; pi < parts.Length; pi++)
                    {
                        string param = parts[pi].Trim();
                        if (param.Length < 2 ||
                            (param[0] != 'q' && param[0] != 'Q'))
                            continue;
                        string rest = param.Substring(1).Trim();
                        if (!rest.StartsWith("=",
                                StringComparison.Ordinal))
                            continue;
                        // First q parameter wins. Spacing
                        // ("q = 0") is still the weight; an
                        // unparsable or NaN weight accepts
                        // nothing, and out-of-range weights
                        // clamp to the RFC 0..1 range instead
                        // of outranking every real entry.
                        double parsedQ;
                        if (!double.TryParse(
                                rest.Substring(1).Trim(),
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo
                                    .InvariantCulture, out parsedQ) ||
                            double.IsNaN(parsedQ))
                            q = 0;
                        else
                            q = Math.Max(0.0, Math.Min(1.0, parsedQ));
                        break;
                    }
                    if (q > bestQ) { bestQ = q; best = candidate; }
                }
                if (best == null) return English;
                tag = best;
            }
            // POSIX locale forms ("fa.UTF-8", "fa@modifier",
            // "prs_AF.UTF-8"): encoding/modifier suffixes carry
            // no language change.
            int suffix = tag.IndexOfAny(new[] { '.', '@' });
            if (suffix >= 0) tag = tag.Substring(0, suffix);
            // Slash/space/pipe/colon/unicode-minus separators
            // ("fa/AF", "fa AF", "fa|AF", "fa:AF") and the
            // fullwidth underscore are the same subtag boundary
            // as '-'.
            tag = tag.Replace('/', '-').Replace(' ', '-')
                     .Replace('|', '-').Replace(':', '-')
                     .Replace('\u2212', '-').Replace('\u2013', '-')
                     .Replace('\uFF3F', '_');
            if (string.Equals(tag, Persian, StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith(Persian + "-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith(Persian + "_", StringComparison.OrdinalIgnoreCase) ||
                // Dari (prs) and bibliographic Persian (per) are the same UI.
                string.Equals(tag, "prs", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("prs-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("prs_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "farsi", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("farsi-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("farsi_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "dari", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("dari-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("dari_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "دری", StringComparison.Ordinal) ||
                string.Equals(tag, "فارسی", StringComparison.Ordinal) ||
                string.Equals(tag, "persian", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("persian-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("persian_", StringComparison.OrdinalIgnoreCase) ||
                // Native spellings a settings/import file may carry;
                // exact match only, so "دریچه" stays English.
                string.Equals(tag, "دری", StringComparison.Ordinal) ||
                tag.StartsWith("دری-", StringComparison.Ordinal) ||
                tag.StartsWith("دری_", StringComparison.Ordinal) ||
                string.Equals(tag, "فارسی", StringComparison.Ordinal) ||
                tag.StartsWith("فارسی-", StringComparison.Ordinal) ||
                tag.StartsWith("فارسی_", StringComparison.Ordinal) ||
                // Arabic-keyboard spellings (yeh U+064A, alef
                // maksura U+0649) an imported settings file may
                // carry: "فارسي"/"دري" fell to English.
                string.Equals(tag, "فارسي", StringComparison.Ordinal) ||
                tag.StartsWith("فارسي-", StringComparison.Ordinal) ||
                tag.StartsWith("فارسي_", StringComparison.Ordinal) ||
                string.Equals(tag, "دري", StringComparison.Ordinal) ||
                tag.StartsWith("دري-", StringComparison.Ordinal) ||
                tag.StartsWith("دري_", StringComparison.Ordinal) ||
                string.Equals(tag, "فارسى", StringComparison.Ordinal) ||
                string.Equals(tag, "درى", StringComparison.Ordinal) ||
                string.Equals(tag, "per", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("per-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("per_", StringComparison.OrdinalIgnoreCase) ||
                // ISO 639-2/3 Persian codes Windows/Office culture
                // data can carry ("fas", Iranian Persian "pes"):
                // without them a Persian culture fell to English.
                string.Equals(tag, "fas", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("fas-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("fas_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tag, "pes", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("pes-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("pes_", StringComparison.OrdinalIgnoreCase))
                return Persian;
            return English;
        }

        // Explicit English tag ("en", "en-US", "eng",
        // "english") for Accept-Language negotiation: every
        // other non-Persian tag also normalizes to English,
        // but only these actually ask for it.
        private static bool IsEnglishTag(string candidate)
        {
            string t = (candidate ?? "").Trim();
            int suffix = t.IndexOfAny(new[] { '.', '@' });
            if (suffix >= 0) t = t.Substring(0, suffix);
            t = t.Replace('/', '-').Replace(' ', '-')
                 .Replace('|', '-').Replace(':', '-')
                 .Replace('\u2212', '-').Replace('\u2013', '-')
                 .Replace('\uFF3F', '_');
            return string.Equals(t, English,
                       StringComparison.OrdinalIgnoreCase) ||
                   t.StartsWith(English + "-",
                       StringComparison.OrdinalIgnoreCase) ||
                   t.StartsWith(English + "_",
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(t, "eng",
                       StringComparison.OrdinalIgnoreCase) ||
                   t.StartsWith("eng-",
                       StringComparison.OrdinalIgnoreCase) ||
                   t.StartsWith("eng_",
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(t, "english",
                       StringComparison.OrdinalIgnoreCase) ||
                   t.StartsWith("english-",
                       StringComparison.OrdinalIgnoreCase) ||
                   t.StartsWith("english_",
                       StringComparison.OrdinalIgnoreCase);
        }

        // Small-caps Latin letter -> plain letter, or NUL.
        private static char SmallCap(char c)
        {
            switch (c)
            {
                case '\u1D00': return 'a';
                case '\u0299': return 'b';
                case '\u1D04': return 'c';
                case '\u1D05': return 'd';
                case '\u1D07': return 'e';
                case '\uA730': return 'f';
                case '\u0262': return 'g';
                case '\u029C': return 'h';
                case '\u026A': return 'i';
                case '\u1D0A': return 'j';
                case '\u1D0B': return 'k';
                case '\u029F': return 'l';
                case '\u1D0D': return 'm';
                case '\u0274': return 'n';
                case '\u1D0F': return 'o';
                case '\u1D18': return 'p';
                case '\uA7AF': return 'q';
                case '\u0280': return 'r';
                case '\uA731': return 's';
                case '\u1D1B': return 't';
                case '\u1D1C': return 'u';
                case '\u1D20': return 'v';
                case '\u1D21': return 'w';
                case '\u028F': return 'y';
                case '\u1D22': return 'z';
                default: return '\0';
            }
        }

        // Superscript modifier letter -> plain letter, or NUL.
        private static char ModifierLetter(char c)
        {
            switch (c)
            {
                case '\u1D43': return 'a';
                case '\u1D47': return 'b';
                case '\u1D9C': return 'c';
                case '\u1D48': return 'd';
                case '\u1D49': return 'e';
                case '\u1DA0': return 'f';
                case '\u1D4D': return 'g';
                case '\u02B0': return 'h';
                case '\u2071': return 'i';
                case '\u207F': return 'n';
                case '\u02B2': return 'j';
                case '\u1D4F': return 'k';
                case '\u02E1': return 'l';
                case '\u1D50': return 'm';
                case '\u1D52': return 'o';
                case '\u1D56': return 'p';
                case '\u02B3': return 'r';
                case '\u02E2': return 's';
                case '\u1D57': return 't';
                case '\u1D58': return 'u';
                case '\u1D5B': return 'v';
                case '\u02B7': return 'w';
                case '\u02E3': return 'x';
                case '\u02B8': return 'y';
                case '\u1DBB': return 'z';
                default: return '\0';
            }
        }

        public static bool IsPersian(string language)
        {
            return Normalize(language) == Persian;
        }
    }
}
