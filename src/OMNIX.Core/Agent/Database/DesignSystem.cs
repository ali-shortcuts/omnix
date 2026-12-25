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
            string hay = ((field.Key ?? "") + " " + (field.Label ?? "")).ToLowerInvariant();
            return hints.Any(h => hay.Contains(h));
        }

        /// <summary>Whole-token hint for short Latin codes: "eur" inside
        /// european_goods_price stripped the افغانی format from an AFN
        /// column, while amount_eur / (EUR) must still match. Tokens
        /// split on anything that is not a letter or digit.</summary>
        private static bool HasTokenHint(DbField field, params string[] hints)
        {
            string hay = ((field.Key ?? "") + " " + (field.Label ?? ""))
                .ToLowerInvariant();
            var tokens = new System.Collections.Generic.HashSet<string>(
                hay.Split(new[] { ' ', '_', '-', '(', ')', '[', ']',
                                  '/', '.', ',', ':', ';' },
                          StringSplitOptions.RemoveEmptyEntries));
            return hints.Any(tokens.Contains);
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
        // Per-currency formats for the split summary/totals rows, where the
        // row's currency is known: a مجموع دالر row must not wear افغانی.
        public const string MoneyFormatUsdFa = "#,##0.00\" دالر\";[Red](#,##0.00\" دالر\")";
        public const string MoneyFormatUsdEn = "#,##0.00\" USD\";[Red](#,##0.00\" USD\")";
        public const string MoneyFormatPkrFa = "#,##0\" کلدار\";[Red](#,##0\" کلدار\")";
        public const string MoneyFormatPkrEn = "#,##0\" PKR\";[Red](#,##0\" PKR\")";

        /// <summary>Money format for one known currency choice, or null.</summary>
        public static string MoneyFormatForCurrency(DatabaseSpec spec, string currency)
        {
            // Folded: «افغاني» (Arabic ي) must still wear the AFN
            // format, not fall back to a plain/other-currency one.
            string value = DatabaseSpecParser.FoldKey(currency ?? "");
            // دالر کانادایی/استرالیایی/… is not USD: labelling its split
            // total plain دالر mixes it with USD totals. Only an
            // unqualified (or امریکایی) دالر wears the USD format.
            bool otherDollar = value.Contains("کانادا") ||
                value.Contains("استرالیا") || value.Contains("هنگ") ||
                value.Contains("نیوزیلند") || value.Contains("سنگاپور") ||
                value.Contains("تایوان") || value.Contains("جامائیکا");
            if (!otherDollar && (value.Contains("دالر") ||
                value.Contains("دلار") || value.Contains("usd")))
                return spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn;
            if (value.Contains("کلدار") ||
                value.Contains("pkr"))
                return spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn;
            if (value.Contains("افغانی") ||
                value.Contains("afn"))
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
            var probe = entityFields == null ? null
                : new DbEntity { Fields = new List<DbField>(entityFields) };
            if (probe != null && field != null &&
                AccountingSemantics.CurrencyField(probe) != null &&
                AccountingSemantics.IsMoneyLike(probe, field) &&
                !HasHint(field, "percent", "pct", "فیصد", "درصد", "%"))
                return DecimalFormat;
            return NumberFormatFor(spec, field);
        }

        public static string NumberFormatFor(DatabaseSpec spec, DbField field)
        {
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
                "پوند", "تومان", "ریال") ||
                HasTokenHint(field, "eur", "aed", "gbp", "irr",
                "euro", "dirham", "pound", "toman", "rial");
            bool pkrHint = HasHint(field, "کلدار") ||
                HasTokenHint(field, "pkr");
            int currencyHints = (afnHint ? 1 : 0) + (usdHint ? 1 : 0) +
                                (pkrHint ? 1 : 0);
            if ((field.Type == "money" || field.Type == "formula") &&
                currencyHints == 1)
                return usdHint ? (spec.IsPersian ? MoneyFormatUsdFa : MoneyFormatUsdEn)
                    : pkrHint ? (spec.IsPersian ? MoneyFormatPkrFa : MoneyFormatPkrEn)
                    : (spec.IsPersian ? MoneyFormatFa : MoneyFormatEn);
            if ((field.Type == "money" || field.Type == "formula") &&
                (currencyHints > 1 ||
                 (currencyHints == 0 && otherCurrencyHint)))
                return DecimalFormat;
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
            // Written by ExcelTableBuilder into subtitle row 2, with the
            // build date appended (Jalali fa / Gregorian en).
            return spec.IsPersian
                ? "ثبت و پیگیری روزانه — ردیف‌های نمونه با «(نمونه)» مشخص‌اند"
                : "Daily register — sample rows are marked \"(sample)\"";
        }

        public static string NotesText(DatabaseSpec spec)
        {
            string note = spec.IsPersian
                ? "یادداشت: ستون‌های زرد فرمول خودکارند؛ در آن‌ها تایپ نکنید. ردیف‌های نمونه را حذف کنید."
                : "Note: pale-yellow columns are automatic formulas; do not type in them. Delete the sample rows.";
            // نرخ ثابت هر فروش guidance wherever a snapshot column exists:
            // نرخ فعلی defaults a new row; the stored snapshot is what
            // totals read, so later price changes leave past rows alone.
            bool hasSnapshot = spec.Entities != null && spec.Entities.Any(e =>
                e.Fields != null && e.Fields.Any(f => f.SnapshotFromEntity != null));
            if (hasSnapshot)
                note += spec.IsPersian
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
        /// ExcelTableBuilder consumes it: title/subtitle split, notes row,
        /// column widths, RTL view, print titles/footer/fit, tab colour,
        /// row heights. Medium totals top border stays documented-only.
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
                foreach (string choice in dimension.Choices)
                {
                    rowLabels.Add((fa ? "مجموع " : "Total ") + choice);
                    rowDimensions.Add(dimension);
                    rowValues.Add(choice);
                }
                // Blank واحد پول/واحد rows belong to no per-choice
                // total; mirror the compiler's blank row so the
                // contract and the applied stages never disagree.
                rowLabels.Add((fa ? "مجموع " : "Total ") +
                    (dimension == currencyField
                        ? (fa ? "واحد پول خالی" : "currency blank")
                        : (fa ? "واحد خالی" : "unit blank")));
                rowDimensions.Add(dimension);
                rowValues.Add("");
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
                                    fields.IndexOf(pair.Key) + 1), "<>" + value));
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
                ["actionMap"] = ActionMap(spec, fields, dataEnd, lastCol, totalsRow, notesRow)
            };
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
            if (hex == null || hex.Length != 7 || hex[0] != '#') return -1;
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
                if (ch >= '\u0600' && ch <= '\u06FF') arabic++;
                else if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) latin++;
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
        }

        private static string BoundedText(JToken token, int maxChars)
        {
            if (token == null || token.Type != JTokenType.String) return null;
            string text = ((string)token ?? "").Trim();
            if (text.Length == 0 || text.Length > maxChars) return null;
            if (text.Any(char.IsControl)) return null;
            // A leading '=' would become a formula if written as Value2 on
            // some paths; design text is never a formula.
            if (text.StartsWith("=", StringComparison.Ordinal)) return null;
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
                plan.NotesRowHeightPt = ClampedNumber(notes["rowHeight"], NotesRowHeight, 12, 60);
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
                switch (role)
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
                return title != null && title.Length <= MaxTitleChars;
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
                       list.All(b => b != null && b.Length <= MaxBulletChars);
            }
        }
    }
}
