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
            string v = value.Trim();
            for (int i = 0; i < ProvinceData.GetLength(0); i++)
                if (string.Equals(ProvinceData[i, 0], v, StringComparison.Ordinal) ||
                    string.Equals(ProvinceData[i, 1], v, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static readonly Regex PhoneRegex =
            new Regex(@"^(\+93|0093|0)?7\d{8}$", RegexOptions.Compiled);

        /// <summary>Afghan mobile shape: 07XX XXX XXX or +93 7XX XXX XXX.</summary>
        public static bool IsPhone(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string compact = JalaliCalendar.NormalizeDigits(value)
                .Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "");
            return PhoneRegex.IsMatch(compact);
        }
    }
}
