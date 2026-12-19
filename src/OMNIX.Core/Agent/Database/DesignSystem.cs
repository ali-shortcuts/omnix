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
    /// tiers inside the 80-stage compiled-plan bound.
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

        // Layout rows are the compiler convention: title 1-2, spacer 3,
        // header 4, data from 5. Subtitle/date occupies row 2 once the table
        // builder splits the merged heading (documented hook); until then the
        // subtitle text travels in the design object.
        public const int TitleRow = 1;
        public const int SubtitleRow = 2;
        public const int SpacerRow = 3;

        public static string FontFor(bool persian) { return persian ? FontFa : FontEn; }
        public static string StartAlignment(bool persian) { return persian ? "right" : "left"; }

        public static string TabColorFor(string role)
        {
            if (role == "summary") return TabSummary;
            if (role == "reference") return TabReference;
            return TabData;
        }

        // ---------- alignment / wrap / width per field type ----------
        // Numbers and money are RIGHT-aligned in both languages: digit columns
        // must line up by place value so magnitudes scan vertically; centring
        // money destroys that. IDs, phones, dates and short choices are
        // centred (fixed-width codes, no place-value meaning). Free text
        // follows reading direction: Persian right, English left.
        public static string AlignmentFor(DbField field, bool persian)
        {
            switch (field.Type)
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
            return field.Type == "text" && IsLongText(field);
        }

        private static bool HasHint(DbField field, params string[] hints)
        {
            string hay = ((field.Key ?? "") + " " + (field.Label ?? "")).ToLowerInvariant();
            return hints.Any(h => hay.Contains(h));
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
            switch (field.Type)
            {
                case "id": return 8;
                case "phone": return 16;       // +93 7XX XXX XXX fits unclipped
                case "date":
                case "jalali-date": return 13; // yyyy/mm/dd
                case "choice": return 16;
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
        public const string IntegerFormat = "#,##0;[Red](#,##0)";
        public const string DecimalFormat = "#,##0.00;[Red](#,##0.00)";
        public const string PercentFormat = "0.0%;[Red](0.0%)";
        public const string IdFormat = "0";

        public static string NumberFormatFor(DatabaseSpec spec, DbField field)
        {
            switch (field.Type)
            {
                case "money": return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                case "number":
                    if (HasHint(field, "percent", "rate", "فیصد", "درصد")) return PercentFormat;
                    if (HasHint(field, "gram", "weight", "carat", "گرام", "وزن", "عیار"))
                        return DecimalFormat;
                    return IntegerFormat;
                case "formula":
                    // A formula column's unit lives in its heading, same as
                    // typed columns: فیصدی shows %, وزن (گرام) keeps decimals
                    // (5.00 not 5), (افغانی) shows the AFN label. Integer
                    // format for all three hid real precision.
                    if (HasHint(field, "percent", "pct", "فیصد", "درصد", "%"))
                        return PercentFormat;
                    if (HasHint(field, "gram", "weight", "carat", "گرام", "وزن", "عیار",
                            "لیتر", "litre", "liter"))
                        return DecimalFormat;
                    if (HasHint(field, "افغانی", "afn"))
                        return spec.IsPersian ? MoneyFormatFa : MoneyFormatEn;
                    return IntegerFormat;
                case "date": return AfghanReference.DateFormat;
                case "jalali-date": return AfghanReference.TextFormat;
                case "phone": return AfghanReference.TextFormat;
                case "id": return IdFormat;
                default:
                    // autoFrom text pulls stay text; numeric autoFrom fields
                    // carry type number/money and are handled above.
                    return field.AutoFromEntity != null ? AfghanReference.TextFormat : null;
            }
        }

        // ---------- print / view ----------
        /// <summary>Landscape once the table is too wide for portrait A4.</summary>
        public static string OrientationFor(IEnumerable<DbField> fields)
        {
            var list = fields.ToList();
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

        public static string SubtitleText(DatabaseSpec spec, string sheetTitle)
        {
            // Subtitle/date row is not written yet (title banner spans rows
            // 1-2); the text travels in the design object for that hook.
            return spec.IsPersian
                ? "ثبت و پیگیری روزانه — ردیف‌های نمونه با «(نمونه)» مشخص‌اند"
                : "Daily register — sample rows are marked \"(sample)\"";
        }

        public static string NotesText(DatabaseSpec spec)
        {
            return spec.IsPersian
                ? "یادداشت: ستون‌های زرد فرمول خودکارند؛ در آن‌ها تایپ نکنید. ردیف‌های نمونه را حذف کنید."
                : "Note: pale-yellow columns are automatic formulas; do not type in them. Delete the sample rows.";
        }

        // ---------- WCAG contrast (computed, asserted in tests) ----------
        public static double ContrastRatio(string foreground, string background)
        {
            double a = RelativeLuminance(foreground);
            double b = RelativeLuminance(background);
            double lighter = Math.Max(a, b), darker = Math.Min(a, b);
            return (lighter + 0.05) / (darker + 0.05);
        }

        public static double RelativeLuminance(string hex)
        {
            if (hex == null || hex.Length != 7 || hex[0] != '#')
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

        // ---------- sheet design object embedded in the compiled plan ----------
        /// <summary>
        /// The complete design contract for one sheet. Golden tests assert it;
        /// ExcelTableBuilder.ApplyDesign consumes the parts no stage tool can
        /// apply (column widths, RTL view, print titles/footer/fit, tab colour,
        /// row heights). Still documented-only: subtitle row split, notes row
        /// text, medium totals top border.
        /// </summary>
        public static JObject SheetDesign(DatabaseSpec spec, string role, string title,
            List<DbField> fields, int dataEnd)
        {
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
                    ["key"] = f.Key,
                    ["type"] = f.Type,
                    ["width"] = WidthFor(f),
                    ["alignment"] = AlignmentFor(f, fa),
                    ["verticalAlignment"] = "center",
                    ["wrapText"] = WrapFor(f),
                    ["numberFormat"] = NumberFormatFor(spec, f),
                    ["derived"] = f.IsComputed,
                    ["total"] = f.Total && f.IsNumeric
                });
            }
            var totals = new JArray();
            for (int c = 0; c < fields.Count; c++)
            {
                var f = fields[c];
                if (!f.Total || !f.IsNumeric) continue;
                string col = DatabaseCompiler.ColumnLetter(c + 1);
                totals.Add(new JObject
                {
                    ["column"] = col,
                    ["key"] = f.Key,
                    ["formula"] = "=SUM(" + col + DatabaseCompiler.DataStartRow +
                                  ":" + col + dataEnd + ")",
                    ["numberFormat"] = NumberFormatFor(spec, f)
                });
            }
            return new JObject
            {
                ["version"] = 1,
                ["role"] = role,
                ["language"] = spec.Language,
                ["rtl"] = spec.Rtl,
                ["font"] = FontFor(fa),
                ["tabColor"] = TabColorFor(role),
                ["title"] = new JObject
                {
                    ["range"] = "A" + TitleRow + ":" + lastCol + SubtitleRow,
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
                ["spacerRowHeight"] = SpacerRowHeight,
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
                    ["label"] = fa ? "مجموع" : "Total",
                    ["bold"] = true, ["fillColor"] = AccentTint, ["fontColor"] = Ink,
                    ["border"] = "thin", ["borderTop"] = "medium",
                    ["alignment"] = "right", ["rowHeight"] = TotalsRowHeight,
                    ["cells"] = totals
                },
                ["notes"] = new JObject
                {
                    ["row"] = totalsRow + 2,
                    ["text"] = NotesText(spec),
                    ["fontSize"] = SmallFontSize, ["italic"] = true,
                    ["fontColor"] = Muted, ["alignment"] = StartAlignment(fa),
                    ["wrapText"] = true, ["rowHeight"] = NotesRowHeight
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
                ["actionMap"] = ActionMap(spec, fields, dataEnd, lastCol, totalsRow)
            };
        }

        /// <summary>Where the agent may look/click/write, and where it must not.</summary>
        public static JObject ActionMap(DatabaseSpec spec, List<DbField> fields,
            int dataEnd, string lastCol, int totalsRow)
        {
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
                    "A" + totalsRow + ":" + lastCol + (totalsRow + 2), // totals + notes
                    "outside A:" + lastCol),
                ["derivedDoNotType"] = derived,
                ["derivedMarking"] = "pale-yellow fill + italic; locked when sheet protection is enabled"
            };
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
                return title != null && title.Length <= MaxTitleChars;
            }
            public static bool BulletsFit(IEnumerable<string> bullets)
            {
                var list = (bullets ?? Enumerable.Empty<string>()).ToList();
                return list.Count <= MaxBulletsPerSlide &&
                       list.All(b => b != null && b.Length <= MaxBulletChars);
            }
        }
    }
}
