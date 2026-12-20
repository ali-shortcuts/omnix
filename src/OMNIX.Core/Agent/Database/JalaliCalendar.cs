using System;
using System.Globalization;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Jalali (Solar Hijri / Shamsi) calendar support for Afghan databases.
    /// Conversion is deterministic code (System.Globalization.PersianCalendar),
    /// never model arithmetic. Pure logic: no Office dependency, unit-testable.
    /// </summary>
    public static class JalaliCalendar
    {
        private static readonly PersianCalendar Calendar = new PersianCalendar();

        public static readonly string[] MonthNamesFa =
        {
            "حمل", "ثور", "جوزا", "سرطان", "اسد", "سنبله",
            "میزان", "عقرب", "قوس", "جدی", "دلو", "حوت"
        };

        public static readonly string[] MonthNamesEn =
        {
            "Hamal", "Sawr", "Jawza", "Saratan", "Asad", "Sonbola",
            "Mizan", "Aqrab", "Qaws", "Jadi", "Dalw", "Hut"
        };

        public static bool IsValid(int year, int month, int day)
        {
            if (year < 1200 || year > 1600 || month < 1 || month > 12 || day < 1) return false;
            try { return day <= Calendar.GetDaysInMonth(year, month); }
            catch { return false; }
        }

        public static DateTime ToGregorian(int year, int month, int day)
        {
            if (!IsValid(year, month, day))
                throw new ArgumentException("Invalid Jalali date: " + year + "/" + month + "/" + day + ".");
            return Calendar.ToDateTime(year, month, day, 0, 0, 0, 0);
        }

        public static void FromGregorian(DateTime date, out int year, out int month, out int day)
        {
            year = Calendar.GetYear(date);
            month = Calendar.GetMonth(date);
            day = Calendar.GetDayOfMonth(date);
        }

        /// <summary>Parses "1403/07/15" or "1403-7-15" (Persian/Arabic digits accepted).</summary>
        public static bool TryParse(string text, out int year, out int month, out int day)
        {
            year = month = day = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string normalized = NormalizeDigits(text.Trim());
            string[] parts = normalized.Split(new[] { '/', '-', '.' }, StringSplitOptions.None);
            if (parts.Length != 3) return false;
            // Digits only: "-1403-07-15" / "+1403/07/15" / padded parts are
            // not Jalali dates, however int.TryParse would read them.
            foreach (string part in parts)
            {
                if (part.Length == 0) return false;
                foreach (char c in part)
                    if (c < '0' || c > '9') return false;
            }
            if (!int.TryParse(parts[0], out year) || !int.TryParse(parts[1], out month) ||
                !int.TryParse(parts[2], out day)) return false;
            return IsValid(year, month, day);
        }

        public static string Format(int year, int month, int day)
        {
            return year.ToString("0000", CultureInfo.InvariantCulture) + "/" +
                   month.ToString("00", CultureInfo.InvariantCulture) + "/" +
                   day.ToString("00", CultureInfo.InvariantCulture);
        }

        public static string Format(DateTime gregorian)
        {
            int y, m, d;
            FromGregorian(gregorian, out y, out m, out d);
            return Format(y, m, d);
        }

        public static string Today()
        {
            return Format(DateTime.Today);
        }

        /// <summary>Converts Persian (۰-۹) and Arabic-Indic (٠-٩) digits to ASCII.</summary>
        public static string NormalizeDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c >= '۰' && c <= '۹') chars[i] = (char)('0' + (c - '۰'));
                else if (c >= '٠' && c <= '٩') chars[i] = (char)('0' + (c - '٠'));
            }
            return new string(chars);
        }
    }
}
