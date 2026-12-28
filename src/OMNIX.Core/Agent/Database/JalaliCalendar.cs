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
            FromGregorianCore(date, out year, out month, out day);
            // Supported range is 1200..1600 everywhere else (IsValid,
            // TryParse): emitting e.g. 1178/10/11 for Gregorian 1800
            // produced a Jalali string this class itself rejects.
            if (!IsValid(year, month, day))
            {
                year = month = day = 0;
                throw new ArgumentOutOfRangeException("date",
                    "Gregorian date is outside the supported Jalali range 1200..1600.");
            }
        }

        private static void FromGregorianCore(DateTime date,
            out int year, out int month, out int day)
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
            // Paste artefacts at the edges (BOM/ZWNJ/ZWSP) and
            // fullwidth separators are the same date; internal
            // spaces/mixed separators stay rejected below.
            string normalized = NormalizeDigits(text
                // Bidi marks/isolates wrap dates pasted from
                // RTL UI (WhatsApp/Excel): LRM/RLM/ALM and
                // U+2066-2069 are paste artefacts, not content.
                .Trim('\uFEFF', '\u200C', '\u200B', '\u200D',
                    '\u200E', '\u200F', '\u061C',
                    '\u2066', '\u2067', '\u2068', '\u2069',
                    ' ', '\t')
                .Trim()
                .Replace('／', '/').Replace('－', '-')
                .Replace('．', '.'));
            // One uniform separator: "1403/07-15" is two shapes glued
            // together, not a date anyone typed on purpose.
            char separator = '\0';
            foreach (char c in normalized)
            {
                if (c == '/' || c == '-' || c == '.')
                {
                    if (separator == '\0') separator = c;
                    else if (separator != c) return false;
                }
            }
            if (separator == '\0') return false;
            string[] parts = normalized.Split(separator);
            if (parts.Length != 3) return false;
            // Canonical widths (1403/7/5 allowed): over-wide parts
            // like "0001403/007/015" are not Jalali dates.
            if (parts[0].Length != 4 || parts[1].Length > 2 ||
                parts[2].Length > 2) return false;
            // Digits only: "-1403-07-15" / "+1403/07/15" / padded parts are
            // not Jalali dates, however int.TryParse would read them.
            foreach (string part in parts)
            {
                if (part.Length == 0) return false;
                foreach (char c in part)
                    if (c < '0' || c > '9') return false;
            }
            int parsedYear, parsedMonth, parsedDay;
            if (!int.TryParse(parts[0], out parsedYear) ||
                !int.TryParse(parts[1], out parsedMonth) ||
                !int.TryParse(parts[2], out parsedDay)) return false;
            if (!IsValid(parsedYear, parsedMonth, parsedDay)) return false;
            year = parsedYear; month = parsedMonth; day = parsedDay;
            return true;
        }

        public static string Format(int year, int month, int day)
        {
            // Never emit a date TryParse would reject (1404/12/30 in a
            // common year, month 13, ...): fail at the source.
            if (!IsValid(year, month, day))
                throw new ArgumentException(
                    "Invalid Jalali date: " + year + "/" + month + "/" + day + ".");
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
            FromGregorianCore(shifted, out resultYear, out resultMonth, out resultDay);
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

        /// <summary>
        /// Excel 1900-system serial for a Jalali date. Excel counts
        /// 1900-01-01 (1278/10/11) as serial 1 and invents a
        /// 1900-02-29 at serial 60, so DateTime.ToOADate is off by one
        /// for January/February 1900 and negative before it; dates
        /// before 1900-01-01 have no Excel serial at all and throw.
        /// </summary>
        public static double ToExcelSerial(int year, int month, int day)
        {
            DateTime gregorian = ToGregorian(year, month, day);
            if (gregorian < new DateTime(1900, 1, 1))
                throw new ArgumentOutOfRangeException("year",
                    "Jalali dates before 1278/10/11 (1900-01-01) have no Excel serial.");
            return OMNIX.Core.Tools.ExcelSerialDate.ToSerial(gregorian);
        }

        /// <summary>Inverse of ToExcelSerial. Serial 60 is Excel's
        /// invented 1900-02-29 and has no Jalali date; fractional
        /// serials carry a time of day this date-only API rejects.</summary>
        public static void FromExcelSerial(double serial,
            out int year, out int month, out int day)
        {
            year = month = day = 0;
            if (double.IsNaN(serial) || double.IsInfinity(serial) ||
                serial < 1 || serial > 2958465 ||
                serial != Math.Floor(serial))
                throw new ArgumentOutOfRangeException("serial",
                    "Excel serial must be a whole number in 1..2958465.");
            if (serial == 60)
                throw new ArgumentOutOfRangeException("serial",
                    "Excel serial 60 is the invented 1900-02-29; no Jalali date exists.");
            int days = (int)serial - (serial > 60 ? 1 : 0);
            DateTime gregorian = new DateTime(1899, 12, 31).AddDays(days);
            FromGregorian(gregorian, out year, out month, out day);
        }

        /// <summary>Converts Persian (۰-۹), Arabic-Indic (٠-٩) and
        /// fullwidth (０-９) digits to ASCII.</summary>
        public static string NormalizeDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c >= '۰' && c <= '۹') chars[i] = (char)('0' + (c - '۰'));
                else if (c >= '٠' && c <= '٩') chars[i] = (char)('0' + (c - '٠'));
                else if (c >= '０' && c <= '９') chars[i] = (char)('0' + (c - '０'));
            }
            return new string(chars);
        }
    }
}
