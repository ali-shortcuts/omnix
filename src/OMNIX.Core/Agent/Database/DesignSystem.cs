using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Deterministic design system for generated Office documents. Every visual
    /// decision (palette, alignment, widths, number formats, print setup, tab
    /// colours, Word/PowerPoint type scale) is a constant or a pure function of
    /// the validated spec here — never model taste. Rationale, contrast ratios
    /// and sources: docs/DESIGN-SYSTEM.md. Pure logic, golden-testable.
    ///
    /// Application model: DatabaseCompiler embeds SheetDesign(...) into each
    /// create_data_table step as args["design"] (asserted by tests; consumed by
    /// ExcelTableBuilder.ApplyDesign for column widths, RTL sheet view, tab
    /// colour, row heights, body font and print setup) AND emits real
    /// finishing stages (header/title
    /// style, tab colour, print orientation, totals row, banding/negative
    /// conditional formatting) with the existing whitelisted tools, in priority
    /// tiers inside the compiled-plan stage bound.
    /// </summary>
    public static class DesignSystem
    {
        // ---------- palette: one accent family + semantics, no rainbow ----------
        // Every text/background pair below is >= 4.5:1 (WCAG 2.2 AA for normal
        // text); tests recompute the ratios from these constants.
        public const string Accent = "#0F4C5C";        // deep teal: header fill, titles, data tab
        public const string AccentInk = "#FFFFFF";     // text on Accent (9.51:1)
        public const string AccentTint = "#DCE9ED";    // totals / summary-value fill
        public const string Ink = "#1A2B33";           // body text (14.61:1 on white)
        public const string Paper = "#FFFFFF";
        public const string BandFill = "#EEF4F6";      // even-row band (ink 13.15:1)
        public const string DerivedFill = "#FFF4D6";   // computed-column tint (ink 13.33:1)
        public const string Muted = "#4A5A61";         // subtitle/notes text (7.18:1 on white)
        public const string Border = "#B9CBD1";        // decorative grid (redundant with banding)
        public const string SuccessText = "#14663A";   // on SuccessFill 6.05:1
        public const string SuccessFill = "#E2F2E7";
        public const string WarningText = "#7A4D00";   // on WarningFill 6.47:1
        public const string WarningFill = "#FFF1CC";
        public const string DangerText = "#9B1C1C";    // on DangerFill 6.94:1
        public const string DangerFill = "#FDE8E8";
        public const string TabData = Accent;
        public const string TabSummary = "#8A5A00";    // dark gold: report sheet (5.93:1 on white)
        public const string TabReference = "#5B6B72";  // grey: lists/reference (5.54:1 on white)

        // ---------- type & layout (Excel) ----------
        // Tahoma ships with Windows and renders Persian cleanly; Calibri is the
        // Latin default. Sizes: title 18 (matches ExcelTableBuilder heading),
        // header/body 11, subtitle/notes 10.
        public const string FontFa = "Tahoma";
        public const string FontEn = "Calibri";
        public const int TitleFontSize = 18;
        public const int HeaderFontSize = 11;
        public const int BodyFontSize = 11;
        public const int SmallFontSize = 10;
        public const double TitleRowHeight = 32;
        public const double SubtitleRowHeight = 18;
        public const double SpacerRowHeight = 8;
        public const double HeaderRowHeight = 30;
        public const double DataRowHeight = 18;
        public const double TotalsRowHeight = 20;
        public const double NotesRowHeight = 30;
        // Top navigation tabs row (row 3, the old spacer): one
        // hyperlink tab per workbook sheet, frozen with the title
        // rows so sections open from the TOP of the workbook
        // (Ali: فهرست‌ها/اجناس/مشتریان must not sit only as sheet
        // tabs at the bottom).
        public const double NavRowHeight = 22;
        // Every section gets a top tab: the old 12-tab bound
        // silently omitted sections of a wide build (only the
        // summary/current sheet were rescued). 64 covers the
        // compiler's widest build (32 entities + lists + summary)
        // with headroom, while still bounding a hostile design
        // object supplied to create_data_table.
        public const int MaxNavTabs = 64;

        // Layout rows are the compiler convention: title 1, subtitle/date 2,
        // spacer 3, header 4, data from 5. ExcelTableBuilder splits the
        // heading into title row 1 + subtitle row 2 when a design object is
        // present (ResolveExcelRows below).
        public const int TitleRow = 1;
        public const int SubtitleRow = 2;
        public const int SpacerRow = 3;

        public static string FontFor(bool persian) { return persian ? FontFa : FontEn; }
        public static string StartAlignment(bool persian) { return persian ? "right" : "left"; }

        public static string TabColorFor(string role)
        {
            string folded = NormalizeRole(role);
            if (folded == "summary") return TabSummary;
            if (folded == "reference") return TabReference;
            return TabData;
        }

        /// <summary>Known sheet roles only, folded (fullwidth/padded
        /// spellings included); anything else is a data sheet, never
        /// emitted verbatim into the design contract.</summary>
        private static string NormalizeRole(string role)
        {
            string folded = FoldHint((role ?? "").Trim());
            return folded == "summary" || folded == "reference"
                ? folded : "data";
        }

        private static string TypeOf(DbField field)
        {
            return field == null ? ""
                : (field.Type ?? "").Trim().ToLowerInvariant();
        }

        // ---------- alignment / wrap / width per field type ----------
        // Numbers and money are RIGHT-aligned in both languages: digit columns
        // must line up by place value so magnitudes scan vertically; centring
        // money destroys that. IDs, phones, dates and short choices are
        // centred (fixed-width codes, no place-value meaning). Free text
        // follows reading direction: Persian right, English left.
        public static string AlignmentFor(DbField field, bool persian)
        {
            switch (TypeOf(field))
            {
                case "id":
                case "phone":
                case "date":
                case "jalali-date":
                case "choice":
                    return "center";
                case "money":
                case "number":
                case "formula":
                    return "right";
                default: // text, lookup
                    return StartAlignment(persian);
            }
        }

        public static bool WrapFor(DbField field)
        {
            // Wrap only long-text columns; wrapping names/amounts clips at the
            // fixed data row height and breaks the register grid.
            return TypeOf(field) == "text" && IsLongText(field);
        }

        /// <summary>Fold for hint matching: Arabic-keyboard ي/ك,
        /// hamza spellings and ZWNJ (FoldFa, the one vocabulary
        /// fold) plus fullwidth ASCII (％, ＵＳＤ pasted from other
        /// tools). Raw matching missed فيصد/يادداشت/％ headings and
        /// formatted a percent column as an integer.</summary>
        private static string FoldHint(string text)
        {
            string folded = AccountingSemantics.FoldFa(text ?? "");
            var chars = folded.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] >= '\uFF01' && chars[i] <= '\uFF5E')
                    chars[i] = (char)(chars[i] - 0xFEE0);
                else if (chars[i] == '\u3000') chars[i] = ' ';
            }
            return new string(chars).ToLowerInvariant();
        }

        /// <summary>Percent-hinted field: stores a fraction
        /// (0.1 = 10.0%). Shared by the format choice and sample
        /// normalization so the convention cannot drift.</summary>
        public static bool IsPercentField(DbField field)
        {
            return field != null &&
                   HasHint(field, "percent", "pct", "فیصد", "درصد", "%");
        }

        private static bool HasHint(DbField field, params string[] hints)
        {
            if (field == null) return false;
            string hay = FoldHint((field.Key ?? "") + " " +
                                  (field.Label ?? ""));
            // Token matching, not substring: program/banknote/
            // stockholm/descending and تلگرام/مسیر/نامه contain
            // gram/note/stock/desc/گرام/سیر/نام buried inside
            // another word and were formatted/widened as those
            // hints. Legit compounds survive via HintMatches.
            var tokens = new List<string>();
            var current = new System.Text.StringBuilder();
            foreach (char ch in hay)
            {
                if (char.IsLetterOrDigit(ch)) current.Append(ch);
                else
                {
                    if (current.Length > 0)
                    { tokens.Add(current.ToString()); current.Length = 0; }
                    if (ch == '%') tokens.Add("%");
                }
            }
            if (current.Length > 0) tokens.Add(current.ToString());
            return hints.Any(h =>
            {
                string hint = FoldHint(h);
                return tokens.Any(t => HintMatches(t, hint));
            });
        }

        private static bool HintMatches(string token, string hint)
        {
            if (token == hint) return true;
            bool latin = hint.All(c => c >= 'a' && c <= 'z');
            if (latin)
            {
                foreach (string suffix in new[]
                    { "s", "es", "ing", "ed" })
                    if (token == hint + suffix) return true;
                if (hint.Length > 1 && hint.EndsWith("y") &&
                    token == hint.Substring(0, hint.Length - 1) + "ies")
                    return true;
                if (hint == "desc")
                    return token == "description" ||
                           token == "descriptions" ||
                           token == "descriptive";
                if (hint == "percent")
                    return token == "percentage" ||
                           token == "percentages";
                if (hint == "address" && token == "addressline")
                    return true;
                if (hint == "name")
                    return token == "fullname" || token == "username" ||
                           token == "surname" || token == "firstname" ||
                           token == "lastname" || token == "middlename";
                return false;
            }
            // Persian: suffixes attach (توضیحات, فیصدی, یادداشتهای);
            // a 4+ letter hint also prefixes compounds written
            // without ZWNJ (نامخانوادگی is نام, 3 letters, and
            // stays out so نامه never matches). کیلو compounds
            // are units; گرم is the گرام spelling variant.
            foreach (string suffix in new[]
                { "ها", "های", "ات", "ی", "گان" })
                if (token == hint + suffix) return true;
            if (hint == "کیلو")
                return token == "کیلوگرم" || token == "کیلوگرام" ||
                       token == "کیلومتر" || token == "کیلومتری";
            if (hint == "گرام" && token == "گرم") return true;
            if (hint == "اسم" && token == "اسامی") return true;
            return hint.Length >= 4 &&
                   token.StartsWith(hint, StringComparison.Ordinal);
        }

        /// <summary>Whole-token hint for short Latin codes: "eur" inside
        /// european_goods_price stripped the افغانی format from an AFN
        /// column, while amount_eur / (EUR) must still match. Tokens
        /// split on anything that is not a letter or digit.</summary>
        private static bool HasTokenHint(DbField field, params string[] hints)
        {
            if (field == null) return false;
            string hay = FoldHint((field.Key ?? "") + " " +
                                  (field.Label ?? ""));
            var tokens = new System.Collections.Generic.HashSet<string>(
                hay.Split(new[] { ' ', '_', '-', '(', ')', '[', ']',
                                  '/', '.', ',', ':', ';', '«', '»',
                                  '"', '\'' },
                          StringSplitOptions.RemoveEmptyEntries));
            return hints.Any(h => tokens.Contains(FoldHint(h)));
        }

        private static bool IsLongText(DbField field)
        {
            return HasHint(field, "address", "note", "desc", "comment",
                "آدرس", "یادداشت", "توضیح", "نشانی");
        }

        private static bool IsNameLike(DbField field)
        {
            return HasHint(field, "name", "نام", "اسم", "تخلص");
        }

        /// <summary>Deterministic column width in Excel character units.</summary>
        public static double WidthFor(DbField field)
        {
            switch (TypeOf(field))
            {
                case "id": return 8;
                case "phone": return 16;       // +93 7XX XXX XXX fits unclipped
                case "date":
                case "jalali-date": return 13; // yyyy/mm/dd
                case "choice":
                    // Longest offered choice (and the heading)
                    // decides: a fixed 16 clipped long choices
                    // (واحد پول names, province/status phrases)
                    // and wasted width on بلی/نخیر. No choices
                    // known keeps the old 16.
                    if (field.Choices == null ||
                        !field.Choices.Any(c =>
                            !string.IsNullOrWhiteSpace(c)))
                        return 16;
                    int longest = Math.Max(
                        (field.Label ?? "").Trim().Length,
                        field.Choices
                            .Select(c => (c ?? "").Trim().Length)
                            .DefaultIfEmpty(0).Max());
                    return Math.Max(12, Math.Min(36, longest + 2));
                case "lookup": return 22;
                case "money": return 18;       // #,##0 افغانی up to tens of millions
                case "formula": return 18;
                case "number": return 14;
                default: // text
                    if (IsLongText(field)) return 36;
                    if (IsNameLike(field)) return 26;
                    return 20;
            }
        }

        // ---------- number formats ----------
        // AFN whole units (Afghanistan does not use puls in registers);
        // decimals only where the field is a measured quantity (grams/weight/
        // carat). Negatives: red parentheses — visible in colour, still
        // unambiguous in black-and-white print, and the parenthesis pad keeps
        // the digit column straight. Zero stays "0": a zero balance (paid in
        // full) is information, a dash would hide it. Percent fields store a
        // fraction (0.1 = 10.0%). Phone/Jalali dates are text so leading zeros
        // and the Jalali calendar survive untouched.
        public const string MoneyFormatFa = "#,##0\" افغانی\";[Red](#,##0\" افغانی\")";
        public const string MoneyFormatEn = "#,##0\" AFN\";[Red](#,##0\" AFN\")";
        // Per-currency formats for the split summary/totals rows, where the
        // row's currency is known: a مجموع دالر row must not wear افغانی.
        public const string MoneyFormatUsdFa = "#,##0.00\" دالر\";[Red](#,##0.00\" دالر\")";
        public const string MoneyFormatUsdEn = "#,##0.00\" USD\";[Red](#,##0.00\" USD\")";
        public const string MoneyFormatPkrFa = "#,##0\" کلدار\";[Red](#,##0\" کلدار\")";
        public const string MoneyFormatPkrEn = "#,##0\" PKR\";[Red](#,##0\" PKR\")";
        // 3-decimal currencies (OMR/KWD/BHD/JOD/...): plain
        // 3-decimal format; the currency column/heading carries
        // the unit, and fils/baisa stay visible.
        public const string ThreeDecimalFormat =
            "#,##0.000;[Red](#,##0.000)";

        /// <summary>Money format for one known currency choice, or null.</summary>
        public static string MoneyFormatForCurrency(DatabaseSpec spec, string currency)
        {
            if (spec == null) return null;
            string value = FoldHint((currency ?? "").Trim());
            // The one currency vocabulary decides: the old substring
            // list labelled دالر باهاما/فیجی (known BSD/FJD) and a
            // mixed افغانی+دالر choice as plain USD, while missing
            // Arabic-keyboard افغاني/كلدار and fullwidth ＵＳＤ.
            var codes = AccountingSemantics
                .CurrenciesNamedInLabel(value);
            if (codes.Length > 1) return null; // mixed: no single unit
            if (codes.Length == 1)
            {
                if (codes[0] == "AFN")
                    return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                if (codes[0] == "USD")
                    return spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn;
                if (codes[0] == "PKR")
                    return spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn;
                if (AccountingSemantics.IsThreeDecimalCurrency(codes[0]))
                    return ThreeDecimalFormat;
                // Whole-unit currencies (JPY/XAF/XOF/ISK): a .00
                // split format shows fractions stored rounding
                // can never hold.
                if (AccountingSemantics.IsWholeUnitCurrency(codes[0]))
                    return IntegerFormat;
                return null;
            }
            // Spellings the vocabulary does not name: legacy hints,
            // folded, and never when two units are named together.
            bool usd = value.Contains("دالر") || value.Contains("دلار") ||
                       value == "usd";
            bool pkr = value.Contains("کلدار") || value == "pkr";
            bool afn = value.Contains("افغانی") || value == "afn";
            if ((usd ? 1 : 0) + (pkr ? 1 : 0) + (afn ? 1 : 0) != 1)
                return null;
            // دالر کانادایی/استرالیایی/… is not USD.
            bool otherDollar = value.Contains("کانادا") ||
                value.Contains("استرالیا") || value.Contains("هنگ") ||
                value.Contains("نیوزیلند") || value.Contains("سنگاپور") ||
                value.Contains("تایوان") || value.Contains("جامائیکا");
            if (usd && !otherDollar)
                return spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn;
            if (pkr)
                return spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn;
            if (afn)
                return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
            return null;
        }
        public const string IntegerFormat = "#,##0;[Red](#,##0)";
        public const string DecimalFormat = "#,##0.00;[Red](#,##0.00)";
        public const string PercentFormat = "0.0%;[Red](0.0%)";
        public const string IdFormat = "0";

        /// <summary>Display format for an AVERAGE of a column: the
        /// column's own format with at least two decimals. Inheriting
        /// the whole-unit AFN/integer format rounded the displayed
        /// average (100.50 افغانی showed as 101 افغانی), so the
        /// گزارش disagreed with the rows it averaged. Currency
        /// suffixes and the red-negative section are preserved;
        /// formats already carrying decimals (USD, grams) and the
        /// percent format (0.0% -> 0.00%) are handled section-wise,
        /// never inside quoted literals.</summary>
        public static string AverageFormat(string format)
        {
            if (string.IsNullOrEmpty(format)) return DecimalFormat;
            var sections = new List<string>();
            var current = new System.Text.StringBuilder();
            bool quoted = false;
            foreach (char c in format)
            {
                if (c == '"') quoted = !quoted;
                if (c == ';' && !quoted)
                { sections.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
            sections.Add(current.ToString());
            for (int i = 0; i < sections.Count; i++)
            {
                string section = sections[i];
                if (section.Contains("#,##0.00") ||
                    section.Contains("0.00%")) continue;
                if (section.Contains("#,##0"))
                    sections[i] = section.Replace("#,##0", "#,##0.00");
                else if (section.Contains("0.0%"))
                    sections[i] = section.Replace("0.0%", "0.00%");
                else if (section.Contains("0%"))
                    sections[i] = section.Replace("0%", "0.00%");
            }
            return string.Join(";", sections);
        }

        /// <summary>
        /// Format in entity context. A sheet with a واحد پول choice holds
        /// افغانی and دالر rows side by side; stamping every amount with
        /// the افغانی suffix (the old behaviour) mislabels each دالر row.
        /// Mixed-currency money therefore gets a plain decimal format —
        /// the currency column and the (افغانی/دالر) heading carry the
        /// unit, and cents survive for دالر amounts.
        /// </summary>
        public static string NumberFormatFor(DatabaseSpec spec,
            IList<DbField> entityFields, DbField field)
        {
            if (field == null) return null;
            if (spec == null) spec = new DatabaseSpec { Language = "en" };
            var probe = entityFields == null ? null
                : new DbEntity
                {
                    Fields = entityFields.Where(f => f != null).ToList()
                };
            var currencyField = probe == null ? null
                : AccountingSemantics.CurrencyField(probe);
            if (probe != null && field != null &&
                currencyField != null &&
                AccountingSemantics.IsMoneyLike(probe, field) &&
                !HasHint(field, "percent", "pct", "فیصد", "درصد", "%"))
                // A mixed sheet offering a 3-decimal currency
                // must show its fils, not cents.
                return currencyField.Choices != null &&
                    currencyField.Choices
                        .SelectMany(AccountingSemantics
                            .CurrenciesNamedInLabel)
                        .Any(AccountingSemantics
                            .IsThreeDecimalCurrency)
                    ? ThreeDecimalFormat : DecimalFormat;
            // Bare-heading derived money (مجموع = {qty}*{نرخ (دالر)},
            // aggregate باقی‌مانده over a USD base): the currency
            // lives on the inputs. Integer format hid the cents
            // MoneyDecimals deliberately stored. Own-heading
            // currency and percent headings keep their own rules.
            if (probe != null && field != null &&
                field.Type == "formula" &&
                !HasHint(field, "percent", "pct", "فیصد", "درصد", "%") &&
                AccountingSemantics.CurrenciesNamedInLabel(
                    field.Label).Length == 0 &&
                AccountingSemantics.IsMoneyLike(probe, field))
            {
                var codes = AccountingSemantics
                    .DerivedCurrencyCodes(probe, field);
                if (codes.Length == 1 && codes[0] == "USD")
                    return spec.IsPersian
                        ? MoneyFormatUsdFa : MoneyFormatUsdEn;
                if (codes.Length == 1 && codes[0] == "PKR")
                    return spec.IsPersian
                        ? MoneyFormatPkrFa : MoneyFormatPkrEn;
                if (codes.Length == 1 && codes[0] == "AFN")
                    return spec.IsPersian
                        ? MoneyFormatFa : MoneyFormatEn;
                if (codes.Any(AccountingSemantics
                        .IsThreeDecimalCurrency))
                    return ThreeDecimalFormat;
                if (codes.Length >= 1) return DecimalFormat;
            }
            return NumberFormatFor(spec, field);
        }

        public static string NumberFormatFor(DatabaseSpec spec, DbField field)
        {
            if (field == null) return null;
            if (spec == null) spec = new DatabaseSpec { Language = "en" };
            // Single-currency label wins: a (دالر)-only sheet formatted
            // as افغانی (and a دالر formula as plain integer, hiding
            // cents) mislabels every amount. Mixed labels keep plain
            // decimal; the currency column carries the unit.
            bool afnHint = HasHint(field, "افغانی") ||
                HasTokenHint(field, "afn");
            bool usdHint = HasHint(field, "دالر", "دلار") ||
                HasTokenHint(field, "usd");
            // Other recognised currencies (یورو/درهم/پوند…) have no
            // dedicated format; plain decimal beats wearing افغانی.
            // Latin codes match whole tokens only (european != eur).
            bool otherCurrencyHint = HasHint(field, "یورو", "درهم",
                "پوند", "تومان", "ریال", "دینار") ||
                HasTokenHint(field, "eur", "aed", "gbp", "irr",
                "euro", "dirham", "pound", "toman", "rial",
                "dinar", "omr", "kwd", "bhd", "jod");
            bool pkrHint = HasHint(field, "کلدار") ||
                HasTokenHint(field, "pkr");
            int currencyHints = (afnHint ? 1 : 0) + (usdHint ? 1 : 0) +
                                (pkrHint ? 1 : 0);
            // Percent guard: فیصدی تخفیف (دالر) is a ratio, not
            // dollars — money format showed 0.1 as $0.10. An
            // amount-labelled field is money, not a ratio:
            // "Amount after 10% discount" / مبلغ با 10% تخفیف
            // wore PercentFormat (1234 -> 123400.0%) because
            // this guard pre-empted the amount+percent money
            // rules in the number/formula branches below.
            if ((field.Type == "formula" || field.Type == "number") &&
                HasHint(field, "percent", "pct", "فیصد", "درصد", "%") &&
                !HasHint(field, "amount", "مبلغ"))
                return PercentFormat;
            // Qualified variants are different currencies: substring
            // hints labelled دالر کانادایی as plain دالر (USD) and
            // روپیه هندی/پاکستانی as افغانی. The one currency
            // vocabulary decides; only AFN/USD/PKR have dedicated
            // suffixes, anything else stays plain decimal.
            if (field.Type == "money" || field.Type == "formula")
            {
                var codes = AccountingSemantics
                    .CurrenciesNamedInLabel(field.Label);
                if (codes.Length == 1)
                {
                    if (codes[0] == "AFN")
                        return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                    if (codes[0] == "USD")
                        return spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn;
                    if (codes[0] == "PKR")
                        return spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn;
                    if (AccountingSemantics
                            .IsThreeDecimalCurrency(codes[0]))
                        return ThreeDecimalFormat;
                    // Whole-unit currency: plain decimal showed
                    // .00 under whole-unit stored rounding.
                    return AccountingSemantics
                        .IsWholeUnitCurrency(codes[0])
                        ? IntegerFormat : DecimalFormat;
                }
                if (codes.Length > 1)
                    return codes.Any(AccountingSemantics
                            .IsThreeDecimalCurrency)
                        ? ThreeDecimalFormat : DecimalFormat;
                if (HasTokenHint(field, "cad", "aud", "nzd", "inr", "egp"))
                    return DecimalFormat;
            }
            if ((field.Type == "money" || field.Type == "formula") &&
                currencyHints == 1)
                return usdHint ? (spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn)
                    : pkrHint ? (spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn)
                    : (spec.IsPersian ? MoneyFormatFa : MoneyFormatEn);
            if ((field.Type == "money" || field.Type == "formula") &&
                (currencyHints > 1 ||
                 (currencyHints == 0 && otherCurrencyHint)))
                return DecimalFormat;
            // A text autoFrom pull is a formula cell: the "@"
            // text format over its range (format stage first,
            // fill-down after) stores the copied formula as
            // inert text — the shape the table builder bans
            // on typed cells. General displays the pulled
            // text verbatim; input text columns keep "@".
            if (field.AutoFromEntity != null &&
                field.Type == "text")
                return null;
            switch (field.Type)
            {
                case "money":
                    // Field's own currency wins: a USD/PKR column must
                    // not wear the AFN format (USD cents hidden).
                    if (HasHint(field, "usd", "dollar", "دالر"))
                        return spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn;
                    if (HasHint(field, "pkr", "کلدار"))
                        return spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn;
                    return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                case "number":
                    // Currency-labelled number is money, whatever its
                    // label also mentions: "amount with 10% discount
                    // (USD)" wore PercentFormat (1234 -> 123400.0%) and
                    // a plain "Price (USD)" number hid its cents under
                    // IntegerFormat. Currency wins over percent here,
                    // exactly as in the formula branch below.
                    if (HasHint(field, "usd", "dollar", "دالر"))
                        return spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn;
                    if (HasHint(field, "pkr", "کلدار"))
                        return spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn;
                    if (HasHint(field, "افغانی", "afn"))
                        return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                    if (HasHint(field, "amount", "مبلغ", "قیمت") &&
                        HasHint(field, "%", "فیصد", "درصد"))
                        return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                    // "rate" alone is a price/نرخ, not a fraction: a number
                    // field keyed exchange_rate displayed 70 as 7000.0%.
                    if (HasHint(field, "percent", "pct", "فیصد", "درصد", "%")) return PercentFormat;
                    // Quantities can be fractional (2.5 kg): qty/
                    // quantity/تعداد keep decimals, not whole units.
                    if (HasHint(field, "gram", "weight", "carat", "گرام", "وزن", "عیار",
                            "stock", "remaining", "مقدار", "qty", "quantity",
                            "تعداد", "موجودی", "کیلو", "سیر", "مثقال", "لیتر"))
                        return DecimalFormat;
                    // Years are not quantities: 1403/2015 wore #,##0
                    // and displayed 1,403 / 2,015.
                    if (field.Key == "year" || field.Key == "model_year" ||
                        (field.Label ?? "").Trim() == "سال")
                        return IdFormat;
                    return IntegerFormat;
                case "formula":
                    // A formula column's unit lives in its heading, same as
                    // typed columns: فیصدی shows %, وزن (گرام) keeps decimals
                    // (5.00 not 5), (افغانی) shows the AFN label. Integer
                    // format for all three hid real precision.
                    // Currency first: "amount after 10% discount
                    // (USD)" is money, not a percent fraction.
                    if (HasHint(field, "usd", "dollar", "دالر"))
                        return spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn;
                    if (HasHint(field, "pkr", "کلدار"))
                        return spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn;
                    if (HasHint(field, "افغانی", "afn"))
                        return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                    if (HasHint(field, "amount", "مبلغ", "قیمت") &&
                        HasHint(field, "%", "فیصد", "درصد"))
                        return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                    if (HasHint(field, "percent", "pct", "فیصد", "درصد", "%"))
                        return PercentFormat;
                    if (HasHint(field, "gram", "weight", "carat", "گرام", "وزن", "عیار",
                            "لیتر", "litre", "liter", "نسبت", "ratio",
                            "stock", "remaining", "qty", "quantity", "تعداد",
                            "مقدار", "موجودی", "کیلو", "سیر", "مثقال"))
                        return DecimalFormat;
                    return IntegerFormat;
                case "date": return AfghanReference.DateFormat;
                case "jalali-date": return AfghanReference.TextFormat;
                case "phone": return AfghanReference.TextFormat;
                case "id": return IdFormat;
                case "text":
                case "lookup":
                case "choice":
                    // Capacity columns stay General otherwise:
                    // typing 00123 / 1/2 / 1E5 into a future row
                    // converted to number/date/scientific and
                    // exact MATCH on the text code then failed.
                    return AfghanReference.TextFormat;
                default:
                    // Unknown/computed types never take "@":
                    // on a formula cell it can store the
                    // formula as inert text.
                    return null;
            }
        }

        // ---------- print / view ----------
        /// <summary>Landscape once the table is too wide for portrait A4.</summary>
        public static string OrientationFor(IEnumerable<DbField> fields)
        {
            var list = (fields ?? Enumerable.Empty<DbField>())
                .Where(f => f != null).ToList();
            double width = list.Sum(WidthFor);
            return (list.Count > 7 || width > 110) ? "landscape" : "portrait";
        }

        public static string FreezeAddress(int columnCount)
        {
            // Wide tables also freeze the ID/first column; narrow ones keep
            // the full width scrollable.
            return columnCount >= 8 ? "B" + DatabaseCompiler.DataStartRow
                                    : "A" + DatabaseCompiler.DataStartRow;
        }

        /// <summary>Validate + canonicalise a supplied design.print
        /// object. create_data_table is model-callable and its preview
        /// promises the print setup will be applied, so a malformed
        /// value must be a repair error here, never a silent drop in
        /// the COM writer (bad orientation, reversed repeat rows, a
        /// path footer and a half fit pair all vanished that way;
        /// "Landscape" casing and a 200-char footer were dropped
        /// too). Returns the canonical object the writer consumes;
        /// null/empty stays empty.</summary>
        public static JObject ValidatePrintDesign(JObject print)
        {
            var clean = new JObject();
            if (print == null) return clean;
            var orientation = print["orientation"];
            if (orientation != null &&
                orientation.Type != JTokenType.Null)
            {
                string value = orientation.Type == JTokenType.String
                    ? ((string)orientation).Trim().ToLowerInvariant()
                    : "";
                if (value != "portrait" && value != "landscape")
                    throw new ArgumentException(
                        "design.print.orientation must be portrait or landscape.");
                clean["orientation"] = value;
            }
            bool hasWide = print["fitToPagesWide"] != null &&
                print["fitToPagesWide"].Type != JTokenType.Null;
            bool hasTall = print["fitToPagesTall"] != null &&
                print["fitToPagesTall"].Type != JTokenType.Null;
            if (hasWide != hasTall)
                throw new ArgumentException(
                    "design.print fitToPagesWide and fitToPagesTall must be given together.");
            if (hasWide)
            {
                int wide = IntOr(print["fitToPagesWide"], -1);
                int tall = IntOr(print["fitToPagesTall"], -1);
                if (wide < 0 || wide > 10 || tall < 0 || tall > 100 ||
                    (wide == 0 && tall == 0))
                    throw new ArgumentException(
                        "design.print fit must be 0..10 pages wide and 0..100 tall, not both 0.");
                clean["fitToPagesWide"] = wide;
                clean["fitToPagesTall"] = tall;
            }
            var repeat = print["repeatRows"];
            if (repeat != null && repeat.Type != JTokenType.Null)
            {
                string value = repeat.Type == JTokenType.String
                    ? ((string)repeat).Trim() : "";
                var match = System.Text.RegularExpressions.Regex.Match(
                    value, @"^\$([1-9][0-9]*):\$([1-9][0-9]*)$");
                long first, last;
                if (!match.Success ||
                    !long.TryParse(match.Groups[1].Value, out first) ||
                    !long.TryParse(match.Groups[2].Value, out last) ||
                    first > 1048576 || last > 1048576 || last < first ||
                    last - first + 1 > 100)
                    throw new ArgumentException(
                        "design.print.repeatRows must be like \"$4:$4\" inside the sheet, start not after end, at most 100 repeated rows.");
                clean["repeatRows"] = "$" + first + ":$" + last;
            }
            var footer = print["footer"];
            if (footer != null && footer.Type != JTokenType.Null)
            {
                if (footer.Type != JTokenType.String)
                    throw new ArgumentException(
                        "design.print.footer must be text.");
                string value = (string)footer;
                if (value.Length > 0)
                    clean["footer"] = OMNIX.Core.Security
                        .OfficeWriteSafety
                        .ValidateExcelDesignFooterText(value);
            }
            var gridlines = print["gridlines"];
            if (gridlines != null &&
                gridlines.Type != JTokenType.Null)
            {
                if (gridlines.Type != JTokenType.Boolean)
                    throw new ArgumentException(
                        "design.print.gridlines must be true or false.");
                clean["gridlines"] = (bool)gridlines;
            }
            return clean;
        }

        public static string SubtitleText(DatabaseSpec spec, string sheetTitle)
        {
            // Written by ExcelTableBuilder into subtitle row 2, with the
            // build date appended (Jalali fa / Gregorian en).
            // Null spec reads English, as in NumberFormatFor.
            return spec != null && spec.IsPersian
                ? "ثبت و پیگیری روزانه — ردیف‌های نمونه با «(نمونه)» مشخص‌اند"
                : "Daily register — sample rows are marked \"(sample)\"";
        }

        public static string NotesText(DatabaseSpec spec)
        {
            bool fa = spec != null && spec.IsPersian;
            string note = fa
                ? "یادداشت: ستون‌های زرد فرمول خودکارند؛ در آن‌ها تایپ نکنید. ردیف‌های نمونه را حذف کنید."
                : "Note: pale-yellow columns are automatic formulas; do not type in them. Delete the sample rows.";
            // نرخ ثابت هر فروش guidance wherever a snapshot column exists:
            // نرخ فعلی defaults a new row; the stored snapshot is what
            // totals read, so later price changes leave past rows alone.
            bool hasSnapshot = spec != null && spec.Entities != null &&
                spec.Entities.Any(e => e != null && e.Fields != null &&
                    e.Fields.Any(f => f != null &&
                        f.SnapshotFromEntity != null));
            if (hasSnapshot)
                note += fa
                    ? " نرخ فعلی فقط پیش‌فرض فروش جدید است؛ آن را در «نرخ ثابت هر فروش» همان ردیف بنویسید تا تغییر قیمت جنس، فروش‌های گذشته را تغییر ندهد."
                    : " Current rate only defaults a new sale; write it into that row's fixed rate so later price changes never rewrite past sales.";
            return note;
        }

        // ---------- WCAG contrast (computed, asserted in tests) ----------
        public static double ContrastRatio(string foreground, string background)
        {
            double a = RelativeLuminance(foreground);
            double b = RelativeLuminance(background);
            double lighter = Math.Max(a, b), darker = Math.Min(a, b);
            return (lighter + 0.05) / (darker + 0.05);
        }

        private static bool IsHexColor(string hex)
        {
            // Strict #RRGGBB: int.TryParse/Convert hex accepted
            // "# 12345" / "#12345 " (leading/trailing whitespace)
            // and signed pairs, so a malformed design colour was
            // kept verbatim for the writer instead of falling back.
            if (hex == null || hex.Length != 7 || hex[0] != '#')
                return false;
            for (int i = 1; i < 7; i++)
            {
                char c = hex[i];
                if (!((c >= '0' && c <= '9') ||
                      (c >= 'a' && c <= 'f') ||
                      (c >= 'A' && c <= 'F')))
                    return false;
            }
            return true;
        }

        public static double RelativeLuminance(string hex)
        {
            if (!IsHexColor(hex))
                throw new ArgumentException("Colour must be #RRGGBB: " + hex);
            double r = Channel(hex.Substring(1, 2));
            double g = Channel(hex.Substring(3, 2));
            double b = Channel(hex.Substring(5, 2));
            return 0.2126 * r + 0.7152 * g + 0.0722 * b;
        }

        private static double Channel(string hexPair)
        {
            double v = Convert.ToInt32(hexPair, 16) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        /// <summary>Row height for a wrapped merged note/subtitle:
        /// estimated from text length and the merged width (sum of
        /// column widths). A fixed 30pt clipped the long Persian
        /// note (snapshot guidance) on narrow sheets — garbled,
        /// cut-off text in Ali's photo. Persian glyphs are wider
        /// per character than Latin at the same point size, hence
        /// the 0.82 factor. Bounded so a hostile design cannot
        /// mint a 400pt row.</summary>
        public static double WrappedRowHeight(string text,
            double totalWidthChars, double fontSize, bool persian)
        {
            if (string.IsNullOrEmpty(text)) return NotesRowHeight;
            double size = fontSize > 0 ? fontSize : SmallFontSize;
            double charsPerLine = Math.Max(8d, totalWidthChars) *
                (11d / size) * (persian ? 0.82 : 1d);
            int lines = Math.Max(1, (int)Math.Ceiling(
                text.Length / Math.Max(8d, charsPerLine)));
            double height = lines * (size * 1.55) + 6d;
            return Math.Max(18d, Math.Min(105d, height));
        }

        // ---------- sheet design object embedded in the compiled plan ----------
        /// <summary>
        /// The complete design contract for one sheet. Golden tests assert it;
        /// ExcelTableBuilder consumes it: title/subtitle split, notes row,
        /// column widths, RTL view, print titles/footer/fit, tab colour,
        /// row heights. Medium totals top border stays documented-only.
        /// </summary>
        public static JObject SheetDesign(DatabaseSpec spec, string role, string title,
            List<DbField> fields, int dataEnd)
        {
            return SheetDesign(spec, role, title, fields, dataEnd,
                null, null);
        }

        /// <summary>SheetDesign with the workbook navigation tabs:
        /// navSheets = every sheet in the build (lists, entities,
        /// summary), currentSheet = this sheet. The builder writes
        /// them as hyperlink tabs in row 3 (top of the sheet,
        /// frozen with title/subtitle/header).</summary>
        public static JObject SheetDesign(DatabaseSpec spec, string role, string title,
            List<DbField> fields, int dataEnd,
            List<string> navSheets, string currentSheet)
        {
            // Direct callers bypass parser/compiler validation:
            // null spec/fields died here, a null field entry died
            // in the currency/unit probes, and a capacity-overflow
            // dataEnd emitted negative or beyond-Excel rows.
            // Null spec reads English (NumberFormatFor parity);
            // a null entry keeps its column as a blank text field
            // so later column letters never shift.
            if (spec == null) spec = new DatabaseSpec { Language = "en", Rtl = false };
            fields = (fields ?? new List<DbField>())
                .Select(f => f ?? new DbField
                    { Key = "", Label = "", Type = "text" }).ToList();
            role = NormalizeRole(role);
            title = BoundedTextValue(title, 200) ?? "";
            dataEnd = Math.Max(DatabaseCompiler.DataStartRow,
                Math.Min(1048576 - 256, dataEnd));
            bool fa = spec.IsPersian;
            string lastCol = DatabaseCompiler.ColumnLetter(Math.Max(1, fields.Count));
            int totalsRow = dataEnd + 2;
            var columns = new JArray();
            for (int c = 0; c < fields.Count; c++)
            {
                var f = fields[c];
                columns.Add(new JObject
                {
                    ["column"] = DatabaseCompiler.ColumnLetter(c + 1),
                    ["key"] = f.Key ?? "",
                    ["type"] = f.Type ?? "",
                    ["width"] = WidthFor(f),
                    ["alignment"] = AlignmentFor(f, fa),
                    ["verticalAlignment"] = "center",
                    ["wrapText"] = WrapFor(f),
                    ["numberFormat"] = (JToken)NumberFormatFor(spec, fields, f) ?? JValue.CreateNull(),
                    ["derived"] = f.IsComputed,
                    ["total"] = f.Total && f.IsNumeric && f.Type != "id" && f.Key != "id"
                });
            }
            // Totals contract mirrors the compiler's totals stages exactly:
            // cancelled/returned rows excluded, mixed-currency money split
            // into one row per currency. The old plain =SUM contract
            // contradicted the applied stages (and any consumer of this
            // object would have summed لغو rows and افغانی+دالر together).
            var probe = new DbEntity { Fields = fields };
            var totalFields = fields.Where(f => f.Total && f.IsNumeric && f.Type != "id" && f.Key != "id").ToList();
            var currencyField = AccountingSemantics.CurrencyField(probe);
            var unitField = AccountingSemantics.UnitField(probe);
            // Mirror the compiler's totals layout exactly, unit split
            // included: knowing only currency splits put notesRow
            // inside the unit-split totals rows (grocery notes at 308
            // inside totals 306-315), so notes were merged over and
            // destroyed by the totals stages.
            Func<DbField, DbField> dimensionOf = f =>
                currencyField != null &&
                AccountingSemantics.IsMoneyLike(probe, f)
                    ? currencyField
                    : unitField != null &&
                      AccountingSemantics.IsQuantityLike(probe, f)
                        ? unitField : null;
            var rowLabels = new List<string>();
            var rowDimensions = new List<DbField>();
            var rowValues = new List<string>();
            var splitDimensions = new List<DbField>();
            foreach (var field in totalFields)
            {
                var dimension = dimensionOf(field);
                if (dimension != null && !splitDimensions.Contains(dimension))
                    splitDimensions.Add(dimension);
            }
            if (splitDimensions.Count == 0 ||
                totalFields.Any(f => dimensionOf(f) == null))
            {
                rowLabels.Add(fa ? "مجموع" : "Total");
                rowDimensions.Add(null);
                rowValues.Add(null);
            }
            foreach (var dimension in splitDimensions)
            {
                // Null/blank/duplicate/formula choices are not
                // totals rows, and the walk is capped at the
                // parser's choice bound so a hostile direct spec
                // cannot mint unbounded rows past the Excel limit.
                var splitChoices = (dimension.Choices ??
                        new List<string>())
                    .Select(c => BoundedTextValue(c, 80))
                    .Where(c => c != null)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(60).ToList();
                foreach (string choice in splitChoices)
                {
                    rowLabels.Add((fa ? "مجموع " : "Total ") + choice);
                    rowDimensions.Add(dimension);
                    rowValues.Add(choice);
                }
                // Blank واحد پول/واحد rows belong to no per-choice
                // total; mirror the compiler's blank row so the
                // contract and the applied stages never disagree.
                // A REQUIRED dimension can never be blank, so its
                // blank row is pure zero filler — omitted on both
                // sides (Ali's dashboard of zero rows).
                if (!dimension.Required)
                {
                    rowLabels.Add((fa ? "مجموع " : "Total ") +
                        (dimension == currencyField
                            ? (fa ? "واحد پول خالی" : "currency blank")
                            : (fa ? "واحد خالی" : "unit blank")));
                    rowDimensions.Add(dimension);
                    rowValues.Add("");
                }
            }
            var statusFields = AccountingSemantics.ExcludedStatusFields(probe);
            var totals = new JArray();
            for (int r = 0; r < rowLabels.Count; r++)
                foreach (var f in totalFields)
                {
                    if (dimensionOf(f) != rowDimensions[r]) continue;
                    string col = DatabaseCompiler.ColumnLetter(fields.IndexOf(f) + 1);
                    var criteria = new List<KeyValuePair<string, string>>();
                    foreach (var pair in statusFields)
                        foreach (string value in pair.Value)
                            criteria.Add(new KeyValuePair<string, string>(
                                DatabaseCompiler.ColumnLetter(
                                    fields.IndexOf(pair.Key) + 1),
                                FormulaCatalog.Exclude(value)));
                    if (rowDimensions[r] != null)
                        criteria.Add(new KeyValuePair<string, string>(
                            DatabaseCompiler.ColumnLetter(
                                fields.IndexOf(rowDimensions[r]) + 1),
                            rowValues[r] ?? ""));
                    string formula = criteria.Count == 0
                        ? "=SUM(" + col + DatabaseCompiler.DataStartRow +
                          ":" + col + dataEnd + ")"
                        : FormulaCatalog.SumIfsLocal(col,
                              DatabaseCompiler.DataStartRow, dataEnd, criteria);
                    string format = NumberFormatFor(spec, fields, f);
                    if (rowDimensions[r] == currencyField &&
                        rowDimensions[r] != null)
                        format = MoneyFormatForCurrency(spec, rowValues[r]) ?? format;
                    totals.Add(new JObject
                    {
                        ["column"] = col,
                        ["key"] = f.Key,
                        ["row"] = totalsRow + r,
                        ["label"] = rowLabels[r],
                        ["formula"] = formula,
                        ["numberFormat"] = (JToken)format ?? JValue.CreateNull()
                    });
                }
            // Notes sit below every totals row (a 3-currency sheet has
            // three), with one blank separator row.
            int notesRow = totalsRow +
                (totalFields.Count > 0 ? rowLabels.Count : 1) + 1;
            double totalWidth = fields.Sum(f => WidthFor(f));
            var design = new JObject
            {
                ["version"] = 1,
                ["role"] = role,
                ["language"] = fa ? "fa" : "en",
                ["rtl"] = spec.Rtl,
                ["font"] = FontFor(fa),
                ["tabColor"] = TabColorFor(role),
                ["title"] = new JObject
                {
                    ["range"] = "A" + TitleRow + ":" + lastCol + TitleRow,
                    ["text"] = title,
                    ["fontSize"] = TitleFontSize, ["bold"] = true,
                    ["alignment"] = "center",
                    ["fillColor"] = AccentTint, ["fontColor"] = Accent,
                    ["rowHeight"] = TitleRowHeight
                },
                ["subtitle"] = new JObject
                {
                    ["row"] = SubtitleRow,
                    ["text"] = SubtitleText(spec, title),
                    ["appendDate"] = fa ? "jalali" : "gregorian",
                    ["fontSize"] = SmallFontSize, ["fontColor"] = Muted,
                    ["alignment"] = StartAlignment(fa),
                    ["rowHeight"] = SubtitleRowHeight
                },
                ["spacerRow"] = SpacerRow,
                ["spacerRowHeight"] = navSheets != null &&
                    navSheets.Count > 1 ? NavRowHeight : SpacerRowHeight,
                ["header"] = new JObject
                {
                    ["range"] = "A" + DatabaseCompiler.HeaderRow + ":" + lastCol +
                                DatabaseCompiler.HeaderRow,
                    ["fontSize"] = HeaderFontSize, ["bold"] = true,
                    ["fillColor"] = Accent, ["fontColor"] = AccentInk,
                    ["alignment"] = "center", ["verticalAlignment"] = "center",
                    ["wrapText"] = true, ["border"] = "thin",
                    ["rowHeight"] = HeaderRowHeight,
                    ["filter"] = true
                },
                ["body"] = new JObject
                {
                    ["range"] = "A" + DatabaseCompiler.DataStartRow + ":" + lastCol + dataEnd,
                    ["fontSize"] = BodyFontSize, ["fontColor"] = Ink,
                    ["bandFill"] = BandFill, ["bandRule"] = "=ROW()/2=ROUND(ROW()/2,0)",
                    ["derivedFill"] = DerivedFill, ["derivedItalic"] = true,
                    ["border"] = "thin", ["rowHeight"] = DataRowHeight
                },
                ["columns"] = columns,
                ["totalsRow"] = new JObject
                {
                    ["row"] = totalsRow,
                    ["rows"] = totalFields.Count > 0 ? rowLabels.Count : 0,
                    ["label"] = rowLabels.Count > 0 ? rowLabels[0] : (fa ? "مجموع" : "Total"),
                    ["bold"] = true, ["fillColor"] = AccentTint, ["fontColor"] = Ink,
                    ["border"] = "thin", ["borderTop"] = "medium",
                    ["alignment"] = "right", ["rowHeight"] = TotalsRowHeight,
                    ["cells"] = totals
                },
                ["notes"] = new JObject
                {
                    ["row"] = notesRow,
                    ["text"] = NotesText(spec),
                    ["fontSize"] = SmallFontSize, ["italic"] = true,
                    ["fontColor"] = Muted, ["alignment"] = StartAlignment(fa),
                    ["wrapText"] = true,
                    ["rowHeight"] = Math.Max(NotesRowHeight,
                        WrappedRowHeight(NotesText(spec), totalWidth,
                            SmallFontSize, fa))
                },
                ["freeze"] = FreezeAddress(fields.Count),
                ["print"] = new JObject
                {
                    ["orientation"] = OrientationFor(fields),
                    ["fitToPagesWide"] = 1,
                    ["fitToPagesTall"] = 0, // 0 = as many pages tall as needed
                    ["repeatRows"] = "$" + DatabaseCompiler.HeaderRow +
                                     ":$" + DatabaseCompiler.HeaderRow,
                    ["footer"] = fa ? "&A — صفحه &P از &N" : "&A — Page &P of &N",
                    ["gridlines"] = false
                },
                ["semantic"] = new JObject
                {
                    ["successText"] = SuccessText, ["successFill"] = SuccessFill,
                    ["warningText"] = WarningText, ["warningFill"] = WarningFill,
                    ["dangerText"] = DangerText, ["dangerFill"] = DangerFill,
                    ["negativeRule"] = "cell_value lessThan 0 -> dangerFill (formula/balance columns)"
                },
                ["actionMap"] = ActionMap(spec, fields, dataEnd, lastCol, totalsRow, notesRow)
            };
            // Distinct, in workbook order, EVERY section shown:
            // truncating the tab row omitted whole sections from
            // the top of the workbook (Ali: sections open from
            // the top, all of them). Only a hostile direct caller
            // past MaxNavTabs is bounded, summary/current last.
            var shown = (navSheets ?? new List<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (shown.Count > 1)
            {
                if (shown.Count > MaxNavTabs)
                {
                    var bounded = shown.Take(MaxNavTabs - 2).ToList();
                    string summary = shown[shown.Count - 1];
                    if (!bounded.Contains(summary)) bounded.Add(summary);
                    if (currentSheet != null &&
                        shown.Contains(currentSheet) &&
                        !bounded.Contains(currentSheet))
                        bounded.Add(currentSheet);
                    shown = bounded;
                }
                var tabs = new JArray();
                foreach (string sheet in shown)
                    tabs.Add(new JObject
                    {
                        ["sheet"] = sheet,
                        ["label"] = sheet,
                        ["current"] = string.Equals(sheet,
                            currentSheet,
                            StringComparison.OrdinalIgnoreCase)
                    });
                design["nav"] = new JObject
                {
                    ["row"] = SpacerRow,
                    ["rowHeight"] = NavRowHeight,
                    ["tabs"] = tabs
                };
            }
            return design;
        }

        /// <summary>Where the agent may look/click/write, and where it must not.</summary>
        public static JObject ActionMap(DatabaseSpec spec, List<DbField> fields,
            int dataEnd, string lastCol, int totalsRow)
        {
            return ActionMap(spec, fields, dataEnd, lastCol, totalsRow, totalsRow + 2);
        }

        public static JObject ActionMap(DatabaseSpec spec, List<DbField> fields,
            int dataEnd, string lastCol, int totalsRow, int notesRow)
        {
            fields = (fields ?? new List<DbField>())
                .Select(f => f ?? new DbField { Type = "text" }).ToList();
            dataEnd = Math.Max(DatabaseCompiler.DataStartRow,
                Math.Min(1048576 - 256, dataEnd));
            totalsRow = Math.Max(dataEnd + 1,
                Math.Min(1048576 - 1, totalsRow));
            notesRow = Math.Max(totalsRow,
                Math.Min(1048576, notesRow));
            if (string.IsNullOrEmpty(lastCol) ||
                lastCol.Length > 3 ||
                !lastCol.All(c => c >= 'A' && c <= 'Z'))
                lastCol = DatabaseCompiler.ColumnLetter(
                    Math.Max(1, fields.Count));
            string data = "A" + DatabaseCompiler.DataStartRow + ":" + lastCol + dataEnd;
            var derived = new JArray();
            var inputs = new JArray();
            for (int c = 0; c < fields.Count; c++)
            {
                string col = DatabaseCompiler.ColumnLetter(c + 1);
                string range = col + DatabaseCompiler.DataStartRow + ":" + col + dataEnd;
                if (fields[c].IsComputed) derived.Add(range); else inputs.Add(range);
            }
            return new JObject
            {
                ["selectForCreate"] = "A1:" + lastCol + (DatabaseCompiler.HeaderRow + 1),
                ["selectForFormat"] = data,
                ["selectForVerify"] = "A" + DatabaseCompiler.HeaderRow + ":" + lastCol +
                                      Math.Min(dataEnd, DatabaseCompiler.DataStartRow + 4),
                ["writeOnlyIn"] = inputs,
                ["neverWrite"] = new JArray(
                    "A" + TitleRow + ":" + lastCol + SpacerRow,   // title/subtitle/spacer
                    "A" + DatabaseCompiler.HeaderRow + ":" + lastCol +
                        DatabaseCompiler.HeaderRow,               // headers
                    "A" + totalsRow + ":" + lastCol + notesRow, // totals + notes
                    "outside A:" + lastCol),
                ["derivedDoNotType"] = derived,
                ["derivedMarking"] = "pale-yellow fill + italic; locked when sheet protection is enabled"
            };
        }

        // ---------- consumption plans (pure; writers apply them) ----------
        // create_data_table is model-callable, so a supplied design object is
        // untrusted input: ResolveExcelRows re-validates/clamps every value
        // and drops anything malformed instead of letting it reach COM.

        /// <summary>Excel OLE colour (BGR int) for a #RRGGBB constant;
        /// -1 when malformed. Shared by Excel/Word/PowerPoint writers.</summary>
        public static int OleColor(string hex)
        {
            if (!IsHexColor(hex)) return -1;
            int rgb;
            if (!int.TryParse(hex.Substring(1),
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out rgb))
                return -1;
            return ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
        }

        /// <summary>True when the text is predominantly Arabic-script
        /// (Persian). Writers without a language argument (insert_slide,
        /// paragraph.write rtl flag aside) use this to pick alignment.</summary>
        public static bool IsPersianText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int arabic = 0, latin = 0;
            foreach (char ch in text)
            {
                // Letters only: Persian digits (۱۲۳) and Arabic
                // punctuation (؟) alone flipped an English cell to
                // RTL; presentation forms (ﻡﺮﺣﺒﺎ) counted as
                // neither script and fullwidth Latin (ＡＢＣ) as
                // not Latin, so predominantly-English text read fa.
                if (!char.IsLetter(ch)) continue;
                if ((ch >= '\u0600' && ch <= '\u06FF') ||
                    (ch >= '\u0750' && ch <= '\u077F') ||
                    (ch >= '\u08A0' && ch <= '\u08FF') ||
                    (ch >= '\uFB50' && ch <= '\uFDFF') ||
                    (ch >= '\uFE70' && ch <= '\uFEFF'))
                    arabic++;
                else if ((ch >= 'A' && ch <= 'Z') ||
                         (ch >= 'a' && ch <= 'z') ||
                         (ch >= '\uFF21' && ch <= '\uFF3A') ||
                         (ch >= '\uFF41' && ch <= '\uFF5A') ||
                         (ch >= '\u00C0' && ch <= '\u024F'))
                    latin++;
            }
            return arabic > 0 && arabic >= latin;
        }

        /// <summary>Validated title/subtitle/notes row plan for the Excel
        /// builder. Null text = do not write that row.</summary>
        public sealed class ExcelRowPlan
        {
            public bool SplitHeading;          // title row 1 + subtitle row 2
            public string SubtitleText;        // date already appended
            public int SubtitleRowNumber;
            public string SubtitleAlignment;
            public string SubtitleFontColor;
            public double SubtitleFontSize;
            public double SubtitleRowHeightPt;
            public string NotesText;
            public int NotesRowNumber;
            public string NotesAlignment;
            public string NotesFontColor;
            public double NotesFontSize;
            public double NotesRowHeightPt;
            // Top navigation tabs (row 3): validated sheet names
            // in workbook order + which one is this sheet.
            public List<string> NavSheets = new List<string>();
            public string NavCurrentSheet;
            public double NavRowHeightPt;
        }

        private static string BoundedText(JToken token, int maxChars)
        {
            if (token == null || token.Type != JTokenType.String) return null;
            return BoundedTextValue((string)token, maxChars);
        }

        private static string BoundedTextValue(string raw, int maxChars)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0 || text.Length > maxChars) return null;
            // Bidi overrides, BOM, soft hyphen and lone surrogates
            // spoof or break the written cell exactly as in a sheet
            // name/heading; design text gets the same guard.
            if (DatabaseSpecParser.HasUnsafeText(text)) return null;
            // A leading = + - @ (fullwidth folds included) would
            // become a formula/DDE if written as Value2 on some
            // paths — the sibling IsFormulaLikeCellText set; design
            // text is never a formula.
            char first = text[0];
            if (first >= '\uFF01' && first <= '\uFF5E')
                first = (char)(first - 0xFEE0);
            if (first == '=' || first == '+' || first == '-' ||
                first == '@')
                return null;
            return text;
        }

        private static string ValidColor(JToken token, string fallback)
        {
            string hex = token != null && token.Type == JTokenType.String ? (string)token : null;
            return OleColor(hex) >= 0 ? hex : fallback;
        }

        private static string ValidAlignment(JToken token, bool persian)
        {
            string value = token != null && token.Type == JTokenType.String ? (string)token : null;
            return value == "left" || value == "right" || value == "center"
                ? value : StartAlignment(persian);
        }

        private static double ClampedNumber(JToken token, double fallback, double min, double max)
        {
            if (token == null || (token.Type != JTokenType.Integer &&
                                  token.Type != JTokenType.Float)) return fallback;
            double value = Convert.ToDouble(token,
                System.Globalization.CultureInfo.InvariantCulture);
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            return Math.Max(min, Math.Min(max, value));
        }

        private static int IntOr(JToken token, int fallback)
        {
            if (token == null || token.Type != JTokenType.Integer) return fallback;
            try
            {
                long value = (long)token;
                return value >= int.MinValue && value <= int.MaxValue
                    ? (int)value : fallback;
            }
            catch { return fallback; } // integer beyond Int64 in hostile JSON
        }

        /// <summary>
        /// Resolve subtitle + notes rows from a design object.
        /// Subtitle: only when the heading can split (header row &gt;= 4,
        /// i.e. rows 1-3 are title/subtitle/spacer) and the design carries
        /// subtitle text; the build date is appended in the design's
        /// calendar. Notes: only below the written data (never over data,
        /// totals are the compiler's stage) and within a bounded distance,
        /// so a hostile design cannot write to row 1,000,000.
        /// </summary>
        public static ExcelRowPlan ResolveExcelRows(JObject design, int headerRow,
            int dataRowCount, DateTime today)
        {
            var plan = new ExcelRowPlan();
            if (design == null) return plan;
            // Hostile extremes overflowed firstFreeRow/notes bounds
            // (headerRow+5000 wrapped negative) and could write
            // notes over data; clamp to the sheet grid first.
            headerRow = Math.Max(1, Math.Min(1048576, headerRow));
            dataRowCount = Math.Max(0, Math.Min(1048576, dataRowCount));
            bool persian = design["language"] == null ||
                           design["language"].Type != JTokenType.String ||
                           (string)design["language"] != "en";

            var subtitle = design["subtitle"] as JObject;
            string subtitleText = subtitle != null ? BoundedText(subtitle["text"], 200) : null;
            int subtitleRow = subtitle != null ? IntOr(subtitle["row"], SubtitleRow) : SubtitleRow;
            if (subtitleText != null && headerRow >= 4 &&
                subtitleRow >= 2 && subtitleRow < headerRow)
            {
                string append = subtitle["appendDate"] != null &&
                                subtitle["appendDate"].Type == JTokenType.String
                    ? (string)subtitle["appendDate"] : null;
                string date = append == "jalali" ? JalaliCalendar.Format(today)
                            : append == "gregorian"
                                ? today.ToString("yyyy-MM-dd",
                                    System.Globalization.CultureInfo.InvariantCulture)
                                : null;
                plan.SplitHeading = true;
                plan.SubtitleRowNumber = subtitleRow;
                plan.SubtitleText = date == null ? subtitleText
                    : subtitleText + (persian ? " — " : " — ") + date;
                plan.SubtitleAlignment = ValidAlignment(subtitle["alignment"], persian);
                plan.SubtitleFontColor = ValidColor(subtitle["fontColor"], Muted);
                plan.SubtitleFontSize = ClampedNumber(subtitle["fontSize"], SmallFontSize, 8, 14);
                plan.SubtitleRowHeightPt = ClampedNumber(subtitle["rowHeight"], SubtitleRowHeight, 10, 40);
            }

            // Merged-width estimate from the design columns, so a
            // long Persian subtitle/note gets the height its wrap
            // actually needs instead of clipping at a fixed row.
            double designWidth = 0;
            var designColumns = design["columns"] as JArray;
            if (designColumns != null)
                foreach (var columnToken in designColumns)
                {
                    var column = columnToken as JObject;
                    if (column != null)
                        designWidth += ClampedNumber(
                            column["width"], 0, 0, 60);
                }
            if (plan.SplitHeading && designWidth > 0)
                plan.SubtitleRowHeightPt = Math.Max(
                    plan.SubtitleRowHeightPt,
                    Math.Min(60d, WrappedRowHeight(plan.SubtitleText,
                        designWidth, plan.SubtitleFontSize, persian)));

            // Navigation tabs: only in the spacer row of a split
            // heading, sheet names validated exactly as workbook
            // sheet names, distinct, bounded. Anything malformed
            // drops the whole nav (never a half-written tab row).
            var nav = design["nav"] as JObject;
            var navTabs = nav != null ? nav["tabs"] as JArray : null;
            if (plan.SplitHeading && navTabs != null &&
                navTabs.Count > 1 && navTabs.Count <= MaxNavTabs &&
                IntOr(nav["row"], SpacerRow) == SpacerRow)
            {
                var seen = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                var sheets = new List<string>();
                string current = null;
                bool valid = true;
                foreach (var tabToken in navTabs)
                {
                    var tab = tabToken as JObject;
                    string sheet = tab != null
                        ? BoundedText(tab["sheet"], 31) : null;
                    if (sheet == null ||
                        !DatabaseSpecParser.IsValidSheetName(sheet) ||
                        string.Equals(sheet, "History",
                            StringComparison.OrdinalIgnoreCase) ||
                        !seen.Add(sheet))
                    { valid = false; break; }
                    sheets.Add(sheet);
                    if (tab["current"] != null &&
                        tab["current"].Type == JTokenType.Boolean &&
                        (bool)tab["current"])
                        current = sheet;
                }
                if (valid)
                {
                    plan.NavSheets = sheets;
                    plan.NavCurrentSheet = current;
                    plan.NavRowHeightPt = ClampedNumber(
                        nav["rowHeight"], NavRowHeight, 16, 36);
                }
            }

            var notes = design["notes"] as JObject;
            string notesText = notes != null ? BoundedText(notes["text"], 300) : null;
            int notesRow = notes != null ? IntOr(notes["row"], 0) : 0;
            int firstFreeRow = headerRow + Math.Max(1, dataRowCount) + 2;
            if (notesText != null && notesRow >= firstFreeRow &&
                notesRow <= headerRow + 5000)
            {
                plan.NotesText = notesText;
                plan.NotesRowNumber = notesRow;
                plan.NotesAlignment = ValidAlignment(notes["alignment"], persian);
                plan.NotesFontColor = ValidColor(notes["fontColor"], Muted);
                plan.NotesFontSize = ClampedNumber(notes["fontSize"], SmallFontSize, 8, 14);
                plan.NotesRowHeightPt = ClampedNumber(notes["rowHeight"], NotesRowHeight, 12, 105);
                if (designWidth > 0)
                    plan.NotesRowHeightPt = Math.Max(
                        plan.NotesRowHeightPt,
                        WrappedRowHeight(plan.NotesText, designWidth,
                            plan.NotesFontSize, persian));
            }

            return plan;
        }

        // ---------- Word ----------
        public static class Word
        {
            public const int TitleFontSize = 22;
            public const int Heading1FontSize = 16;
            public const int Heading2FontSize = 13;
            public const int BodyFontSize = 11;
            public const double BodyLineSpacing = 1.15;
            public const double MarginCm = 2.0;          // all sides, A4
            public const string TitleStyle = "Title";
            public const string Heading1Style = "Heading 1";
            public const string Heading2Style = "Heading 2";
            public const string BodyStyle = "Normal";
            public const string TableHeaderFill = Accent;
            public const string TableHeaderFont = AccentInk;
            public const string TableBandFill = BandFill;
            public const bool TableHeaderBold = true;
            public const bool TableHeaderRepeat = true;  // repeat on every page
            public const string PageNumberField = "PAGE"; // footer, centred
            public static string Alignment(bool persian) { return StartAlignment(persian); }
            public static string HeadingColor { get { return Accent; } }

            /// <summary>Validated paragraph formatting for one role; the
            /// Word writer applies exactly this (no writer-local scale).</summary>
            public sealed class ParagraphPlan
            {
                public int FontSize;
                public bool Bold;
                public string FontColor;
                public string FontName;
                public string Alignment;   // center | right | left
                public double LineSpacing; // multiple
                public double SpaceAfterPt;
            }

            public static ParagraphPlan PlanFor(string role, bool persian)
            {
                var plan = new ParagraphPlan
                {
                    FontName = FontFor(persian),
                    LineSpacing = BodyLineSpacing,
                    Alignment = Alignment(persian)
                };
                switch ((role ?? "").Trim().ToLowerInvariant())
                {
                    case "title":
                        plan.FontSize = TitleFontSize; plan.Bold = true;
                        plan.FontColor = Accent; plan.Alignment = "center";
                        plan.SpaceAfterPt = 12;
                        break;
                    case "heading":
                        plan.FontSize = Heading1FontSize; plan.Bold = true;
                        plan.FontColor = HeadingColor; plan.SpaceAfterPt = 6;
                        break;
                    default: // body
                        plan.FontSize = BodyFontSize; plan.Bold = false;
                        plan.FontColor = Ink; plan.SpaceAfterPt = 6;
                        break;
                }
                return plan;
            }
        }

        // ---------- PowerPoint ----------
        public static class Ppt
        {
            public const int TitleFontSize = 32;
            public const int SubtitleFontSize = 20;
            public const int BodyFontSize = 20;
            public const int MinimumFontSize = 18;   // never shrink below this; split the slide
            public const int MaxTitleChars = 60;
            public const int MaxBulletsPerSlide = 6;
            public const int MaxBulletChars = 90;
            public const string TitleColor = Accent;
            public const string BodyColor = Ink;
            public const string Background = Paper;
            public const string AccentBar = Accent;
            public static string Alignment(bool persian) { return StartAlignment(persian); }
            public static bool TitleFits(string title)
            {
                return !string.IsNullOrWhiteSpace(title) &&
                       title.Trim().Length <= MaxTitleChars &&
                       !DatabaseSpecParser.HasUnsafeText(title);
            }
            /// <summary>Validated slide formatting; insert_slide and the
            /// textbox/table capabilities apply exactly this.</summary>
            public sealed class SlidePlan
            {
                public int TitleFontSizePt;
                public int BodyFontSizePt;
                public string TitleColorHex;
                public string BodyColorHex;
                public string BackgroundHex;
                public string AccentBarHex;
                public string FontName;
                public string Alignment; // right | left
                public bool RightToLeft;
            }

            public static SlidePlan PlanFor(bool persian)
            {
                return new SlidePlan
                {
                    TitleFontSizePt = TitleFontSize,
                    BodyFontSizePt = BodyFontSize,
                    TitleColorHex = TitleColor,
                    BodyColorHex = BodyColor,
                    BackgroundHex = Background,
                    AccentBarHex = AccentBar,
                    FontName = FontFor(persian),
                    Alignment = Alignment(persian),
                    RightToLeft = persian
                };
            }

            /// <summary>Never shrink type below the design minimum to make
            /// text fit; split the slide instead (docs/DESIGN-SYSTEM.md).</summary>
            public static double ClampFontSize(double requested)
            {
                if (double.IsNaN(requested) || requested <= 0) return BodyFontSize;
                return Math.Max(MinimumFontSize, Math.Min(96, requested));
            }

            public static bool BulletsFit(IEnumerable<string> bullets)
            {
                var list = (bullets ?? Enumerable.Empty<string>()).ToList();
                return list.Count <= MaxBulletsPerSlide &&
                       list.All(b => !string.IsNullOrWhiteSpace(b) &&
                                     b.Trim().Length <= MaxBulletChars &&
                                     !DatabaseSpecParser.HasUnsafeText(b));
            }
        }
    }
}
