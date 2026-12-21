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

        /// <summary>Days in a Jalali month: 31×6, 30×5, حوت 29 (30 leap).</summary>
        public static int DaysInMonth(int year, int month)
        {
            if (year < 1200 || year > 1600 || month < 1 || month > 12)
                throw new ArgumentException(
                    "Invalid Jalali year/month: " + year + "/" + month + ".");
            return Calendar.GetDaysInMonth(year, month);
        }

        public static bool IsLeapYear(int year)
        {
            if (year < 1200 || year > 1600)
                throw new ArgumentException("Invalid Jalali year: " + year + ".");
            return Calendar.IsLeapYear(year);
        }

        /// <summary>
        /// Date arithmetic through the Gregorian pivot, so month/year
        /// rollover and leap حوت are exact by construction
        /// (1403/12/30 + 1 = 1404/01/01; 1404/12/29 + 1 = 1405/01/01).
        /// Throws when the result leaves the supported 1200..1600 range.
        /// </summary>
        public static void AddDays(int year, int month, int day, int days,
            out int resultYear, out int resultMonth, out int resultDay)
        {
            DateTime shifted = ToGregorian(year, month, day).AddDays(days);
            FromGregorian(shifted, out resultYear, out resultMonth, out resultDay);
            if (!IsValid(resultYear, resultMonth, resultDay))
                throw new ArgumentOutOfRangeException("days",
                    "Result leaves the supported Jalali range 1200..1600.");
        }

        public static string AddDays(string jalaliDate, int days)
        {
            int y, m, d;
            if (!TryParse(jalaliDate, out y, out m, out d))
                throw new ArgumentException("Invalid Jalali date: " + jalaliDate + ".");
            int ry, rm, rd;
            AddDays(y, m, d, days, out ry, out rm, out rd);
            return Format(ry, rm, rd);
        }

        /// <summary>Signed days from the first date to the second.</summary>
        public static int DaysBetween(int year1, int month1, int day1,
            int year2, int month2, int day2)
        {
            return (ToGregorian(year2, month2, day2) -
                    ToGregorian(year1, month1, day1)).Days;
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
