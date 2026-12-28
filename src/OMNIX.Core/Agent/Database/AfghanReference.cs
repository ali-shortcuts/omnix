using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Built-in Afghan reference data so the model never has to recall it:
    /// 34 provinces (Persian + English), AFN number formats, phone shape.
    /// UI/content languages are English + Persian only.
    /// </summary>
    public static class AfghanReference
    {
        // Excel number formats. AFN amounts stay numeric; the label is
        // display-only. Negatives are red parentheses everywhere
        // (kept identical to DesignSystem's formats; asserted in tests).
        public const string MoneyFormatFa = "#,##0\" افغانی\";[Red](#,##0\" افغانی\")";
        public const string MoneyFormatEn = "#,##0\" AFN\";[Red](#,##0\" AFN\")";
        public const string NumberFormat = "#,##0;[Red](#,##0)";
        public const string DecimalFormat = "#,##0.00;[Red](#,##0.00)";
        public const string DateFormat = "yyyy-mm-dd";
        public const string TextFormat = "@";

        private static readonly string[,] ProvinceData =
        {
            { "کابل", "Kabul" }, { "هرات", "Herat" }, { "قندهار", "Kandahar" },
            { "بلخ", "Balkh" }, { "ننگرهار", "Nangarhar" }, { "کندز", "Kunduz" },
            { "هلمند", "Helmand" }, { "غزنی", "Ghazni" }, { "پکتیا", "Paktia" },
            { "بغلان", "Baghlan" }, { "بدخشان", "Badakhshan" }, { "تخار", "Takhar" },
            { "فاریاب", "Faryab" }, { "جوزجان", "Jowzjan" }, { "سمنگان", "Samangan" },
            { "بامیان", "Bamyan" }, { "پروان", "Parwan" }, { "کاپیسا", "Kapisa" },
            { "پنجشیر", "Panjshir" }, { "لوگر", "Logar" }, { "وردک", "Wardak" },
            { "خوست", "Khost" }, { "پکتیکا", "Paktika" }, { "زابل", "Zabul" },
            { "ارزگان", "Uruzgan" }, { "دایکندی", "Daykundi" }, { "غور", "Ghor" },
            { "بادغیس", "Badghis" }, { "فراه", "Farah" }, { "نیمروز", "Nimruz" },
            { "سرپل", "Sar-e Pol" }, { "کنر", "Kunar" }, { "لغمان", "Laghman" },
            { "نورستان", "Nuristan" }
        };

        public static IReadOnlyList<string> ProvinceNamesFa
        {
            get { return Names(0); }
        }

        public static IReadOnlyList<string> ProvinceNamesEn
        {
            get { return Names(1); }
        }

        private static List<string> Names(int column)
        {
            var list = new List<string>();
            for (int i = 0; i < ProvinceData.GetLength(0); i++) list.Add(ProvinceData[i, column]);
            return list;
        }

        public static bool IsProvince(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            // Arabic-keyboard كابل/هرات spellings are the same
            // provinces (ي/ك fold, as everywhere else).
            // FoldFa maps ZWNJ to space, so سر‌پل/دای‌کندی (the
            // common written forms) folded to "سر پل" and never
            // matched stored سرپل/دایکندی. Compare with spaces
            // removed on both sides.
            string v = AccountingSemantics.FoldFa(value)
                .Replace(" ", "").Trim();
            for (int i = 0; i < ProvinceData.GetLength(0); i++)
                if (string.Equals(
                        ProvinceData[i, 0].Replace(" ", ""), v,
                        StringComparison.Ordinal) ||
                    string.Equals(
                        ProvinceData[i, 1].Replace(" ", "")
                            .Replace("-", ""),
                        v.Replace("-", ""),
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static readonly Regex PhoneRegex =
            new Regex(@"^(\+93|0093|0)?7\d{8}$", RegexOptions.Compiled);

        /// <summary>Afghan mobile shape: 07XX XXX XXX or +93 7XX XXX XXX.</summary>
        public static bool IsPhone(string value)
        {
            return CanonicalPhone(value) != null;
        }

        /// <summary>Canonical stored form 07XXXXXXXX, or null when
        /// not an Afghan mobile. IsPhone accepted Persian digits,
        /// +93/0093 and separators, but rows were stored verbatim:
        /// the same customer as ۰۷۰۰۱۲۳۴۵۶ and +93 700 123 456 never
        /// matched in lookup or the unique guard.</summary>
        public static string CanonicalPhone(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string compact = JalaliCalendar.NormalizeDigits(value)
                // Fullwidth plus and dot grouping are the same
                // number pasted from other keyboards/apps.
                .Replace("\uFF0B", "+").Replace(".", "")
                .Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "")
                .Replace("\u00A0", "").Replace("\u200C", "")
                .Replace("\u200B", "").Replace("\t", "")
                // Bidi marks/isolates + narrow NBSP grouping
                // from RTL paste (WhatsApp/Excel) around +93…
                .Replace("\u200E", "").Replace("\u200F", "")
                .Replace("\u061C", "").Replace("\u202F", "")
                .Replace("\u2066", "").Replace("\u2067", "")
                .Replace("\u2068", "").Replace("\u2069", "");
            // Trunk-in-parentheses international form
            // +93 (0)700…: the (0) is the national trunk, not
            // part of the number after the country code.
            if (compact.StartsWith("+9307", StringComparison.Ordinal))
                compact = "+93" + compact.Substring(4);
            else if (compact.StartsWith("009307",
                         StringComparison.Ordinal))
                compact = "0093" + compact.Substring(5);
            if (!PhoneRegex.IsMatch(compact)) return null;
            string national = compact.StartsWith("+93")
                ? compact.Substring(3)
                : compact.StartsWith("0093")
                    ? compact.Substring(4)
                    : compact.StartsWith("0")
                        ? compact.Substring(1)
                        : compact;
            return "0" + national;
        }
    }
}
