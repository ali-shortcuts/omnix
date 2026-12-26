using System;
using System.Collections.Generic;
using System.Globalization;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Amount in words (مبلغ به حروف) for receipts, invoices and
    /// payment vouchers — the line every Afghan shop/government
    /// receipt carries under the figures so the amount cannot be
    /// altered. Excel has no spell-number function (BAHTTEXT is
    /// Thai-only), so code owns it, in Afghan Dari and English.
    ///
    /// Scope is deliberately narrow and exact: whole amounts and
    /// two-decimal money (AFN whole, USD cents — the same precision
    /// AccountingSemantics rounds to), magnitude below 10^15 (Excel's
    /// 15-significant-digit limit). Anything outside throws instead
    /// of spelling a wrong amount on a receipt.
    /// </summary>
    public static class NumberToWords
    {
        private const decimal MaxMagnitude = 1000000000000000m; // 10^15

        private static readonly string[] EnOnes =
        {
            "zero", "one", "two", "three", "four", "five", "six",
            "seven", "eight", "nine", "ten", "eleven", "twelve",
            "thirteen", "fourteen", "fifteen", "sixteen", "seventeen",
            "eighteen", "nineteen"
        };
        private static readonly string[] EnTens =
        {
            "", "", "twenty", "thirty", "forty", "fifty", "sixty",
            "seventy", "eighty", "ninety"
        };
        private static readonly string[] EnScales =
            { "", "thousand", "million", "billion", "trillion" };

        // Afghan Dari forms: نزده (not نوزده), سه‌صد/پنج‌صد hundreds.
        private static readonly string[] FaOnes =
        {
            "صفر", "یک", "دو", "سه", "چهار", "پنج", "شش", "هفت",
            "هشت", "نه", "ده", "یازده", "دوازده", "سیزده", "چهارده",
            "پانزده", "شانزده", "هفده", "هجده", "نزده"
        };
        private static readonly string[] FaTens =
        {
            "", "", "بیست", "سی", "چهل", "پنجاه", "شصت", "هفتاد",
            "هشتاد", "نود"
        };
        private static readonly string[] FaHundreds =
        {
            "", "یکصد", "دوصد", "سه‌صد", "چهارصد", "پنج‌صد", "شش‌صد",
            "هفت‌صد", "هشت‌صد", "نه‌صد"
        };
        private static readonly string[] FaScales =
            { "", "هزار", "میلیون", "میلیارد", "تریلیون" };

        /// <summary>English words: 1234.5 -> "one thousand two hundred
        /// thirty-four point five". Fraction digits are spelled one by
        /// one (trailing zeros trimmed), never rounded away.</summary>
        public static string English(decimal value)
        {
            return Spell(value, false);
        }

        /// <summary>Dari words: 1234 -> "یک هزار و دوصد و سی و چهار".
        /// Fraction: "ممیز" plus digit words, as read aloud.</summary>
        public static string Persian(decimal value)
        {
            return Spell(value, true);
        }

        /// <summary>
        /// Money line for a receipt: Money(1250, true, "افغانی", null)
        /// -> "یک هزار و دوصد و پنجاه افغانی";
        /// Money(12.34, false, "dollars", "cents") -> "twelve dollars
        /// and thirty-four cents". The amount is first rounded to the
        /// minor unit exactly as Excel ROUND does (half away from
        /// zero), so the words always match the rounded figure the
        /// sheet shows — never the unrounded input. With no minor
        /// unit the amount rounds to whole major units (AFN).
        /// </summary>
        public static string Money(decimal amount, bool persian,
            string majorUnit, string minorUnit)
        {
            if (string.IsNullOrWhiteSpace(majorUnit))
                throw new ArgumentException(
                    "major currency unit is required.", "majorUnit");
            // The unit is printed on a receipt next to the spelled
            // amount: a bidi-override or newline in it can visually
            // reorder/forge that line while the figures stay true.
            ValidateUnit(majorUnit, "majorUnit");
            if (!string.IsNullOrWhiteSpace(minorUnit))
                ValidateUnit(minorUnit, "minorUnit");
            CheckMagnitude(amount);
            bool hasMinor = !string.IsNullOrWhiteSpace(minorUnit);
            decimal rounded = Math.Round(amount, hasMinor ? 2 : 0,
                MidpointRounding.AwayFromZero);
            // Rounding itself can cross the bound: 999,999,999,999,999.995
            // passes CheckMagnitude, then rounds to exactly 10^15, whose
            // scale word does not exist (IndexOutOfRange on a receipt).
            CheckMagnitude(rounded);
            long whole = (long)Math.Truncate(Math.Abs(rounded));
            int minor = hasMinor
                ? (int)Math.Round((Math.Abs(rounded) - whole) * 100m)
                : 0;
            string joiner = persian ? " و " : " and ";
            string text = (rounded < 0 ? (persian ? "منفی " : "minus ") : "") +
                WholeWords(whole, persian) + " " + majorUnit.Trim();
            if (minor > 0)
                text += joiner + WholeWords(minor, persian) + " " +
                        minorUnit.Trim();
            return text;
        }

        private static void ValidateUnit(string unit, string param)
        {
            foreach (char c in unit)
                if (char.IsControl(c) ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    c == '\u200E' || c == '\u200F' ||
                    c == '\u061C' || c == '\uFEFF')
                    throw new ArgumentException(
                        "currency unit must be plain text (no control " +
                        "or bidi-override characters).", param);
        }

        private static string Spell(decimal value, bool persian)
        {
            CheckMagnitude(value);
            if (value == 0m) return persian ? FaOnes[0] : EnOnes[0];
            string sign = value < 0 ? (persian ? "منفی " : "minus ") : "";
            decimal abs = Math.Abs(value);
            long whole = (long)Math.Truncate(abs);
            string text = sign + WholeWords(whole, persian);
            decimal fraction = abs - whole;
            if (fraction > 0m)
            {
                // Exact decimal digits, trailing zeros trimmed; the
                // magnitude bound keeps this at most 28 digits and a
                // receipt amount never legitimately carries more.
                string digits = fraction.ToString(
                    "0.############################",
                    CultureInfo.InvariantCulture).Substring(2)
                    .TrimEnd('0');
                var words = new List<string>();
                foreach (char c in digits)
                    words.Add(persian ? FaOnes[c - '0'] : EnOnes[c - '0']);
                text += (persian ? " ممیز " : " point ") +
                        string.Join(" ", words);
            }
            return text;
        }

        private static void CheckMagnitude(decimal value)
        {
            if (Math.Abs(value) >= MaxMagnitude)
                throw new ArgumentOutOfRangeException("value",
                    "amount in words supports magnitudes below 10^15 " +
                    "(Excel's 15-digit precision).");
        }

        private static string WholeWords(long value, bool persian)
        {
            if (value == 0) return persian ? FaOnes[0] : EnOnes[0];
            var groups = new List<string>();
            int scale = 0;
            while (value > 0)
            {
                int group = (int)(value % 1000);
                if (group > 0)
                {
                    string words = ThreeDigits(group, persian);
                    string scaleWord = persian
                        ? FaScales[scale] : EnScales[scale];
                    groups.Insert(0, scaleWord.Length == 0
                        ? words : words + " " + scaleWord);
                }
                value /= 1000;
                scale++;
            }
            return string.Join(persian ? " و " : " ", groups);
        }

        private static string ThreeDigits(int value, bool persian)
        {
            var parts = new List<string>();
            int hundreds = value / 100;
            int rest = value % 100;
            if (hundreds > 0)
                parts.Add(persian
                    ? FaHundreds[hundreds]
                    : EnOnes[hundreds] + " hundred");
            if (rest >= 20)
            {
                string tens = persian ? FaTens[rest / 10] : EnTens[rest / 10];
                int ones = rest % 10;
                if (ones == 0) parts.Add(tens);
                else parts.Add(persian
                    ? tens + " و " + FaOnes[ones]
                    : tens + "-" + EnOnes[ones]);
            }
            else if (rest > 0)
                parts.Add(persian ? FaOnes[rest] : EnOnes[rest]);
            return string.Join(persian ? " و " : " ", parts);
        }
    }
}
