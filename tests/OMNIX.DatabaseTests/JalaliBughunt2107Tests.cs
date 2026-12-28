using System;
using System.Collections.Generic;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Util;

// Bug-hunt lane B (2026-12-22 21:07): Jalali date / Persian numbers
// particles. Regression tests for defects found particle-by-particle:
// thousands-comma money misparse (1,000 -> 1), European separator
// shapes, Excel ROUND negative digits, Jalali Format/parse contract,
// currency-name variants, allocation overflow.
internal static class JalaliBughunt2107Tests
{
    private static Action<bool, string> _check;
    private static void Check(bool ok, string name) { _check(ok, name); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static decimal Safe(Func<decimal> f)
    {
        try { return f(); } catch { return decimal.MinValue; }
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        JalaliParticles();
        LocalizedNumberParticles();
        MoneyParticles();
    }

    private static void JalaliParticles()
    {
        int y, m, d;
        // Leap boundary 1403 (leap) / 1404 (common), weekday anchor.
        Check(JalaliCalendar.IsLeapYear(1403) && !JalaliCalendar.IsLeapYear(1404),
            "jalali2107: 1403 leap, 1404 common");
        Check(JalaliCalendar.ToGregorian(1403, 1, 1).DayOfWeek == DayOfWeek.Wednesday,
            "jalali2107: 1403/01/01 is Wednesday (2024-03-20)");
        Check(JalaliCalendar.ToGregorian(1404, 1, 1).DayOfWeek == DayOfWeek.Friday,
            "jalali2107: 1404/01/01 is Friday (2025-03-21)");

        // Format must never emit a date TryParse would reject.
        Check(Throws(() => JalaliCalendar.Format(1404, 12, 30)),
            "jalali2107: Format rejects 1404/12/30 (common-year Hut 30)");
        Check(Throws(() => JalaliCalendar.Format(1403, 13, 1)),
            "jalali2107: Format rejects month 13");
        Check(Throws(() => JalaliCalendar.Format(1403, 7, 31)),
            "jalali2107: Format rejects 31 Mizan");
        Check(Throws(() => JalaliCalendar.Format(new DateTime(1800, 1, 1))),
            "jalali2107: Format(Gregorian 1800) throws instead of emitting out-of-range 1178/10/11");
        Check(Throws(() => JalaliCalendar.FromGregorian(
                new DateTime(1800, 1, 1), out y, out m, out d)),
            "jalali2107: FromGregorian outside 1200..1600 throws");

        // TryParse contract: outs zeroed on failure, uniform separator,
        // canonical part widths, fullwidth digits accepted like
        // LocalizedNumber already accepts them.
        bool ok = JalaliCalendar.TryParse("1404/12/30", out y, out m, out d);
        Check(!ok && y == 0 && m == 0 && d == 0,
            "jalali2107: TryParse failure zeroes outs");
        Check(!JalaliCalendar.TryParse("1403/07-15", out y, out m, out d),
            "jalali2107: TryParse rejects mixed separators");
        Check(!JalaliCalendar.TryParse("0001403/007/015", out y, out m, out d),
            "jalali2107: TryParse rejects over-wide parts");
        Check(JalaliCalendar.TryParse("１４０３/０７/１５", out y, out m, out d) &&
              y == 1403 && m == 7 && d == 15,
            "jalali2107: TryParse accepts fullwidth digits");
        Check(JalaliCalendar.NormalizeDigits("１４０３") == "1403",
            "jalali2107: NormalizeDigits maps fullwidth digits");

        // Month-key parse shares the same contract.
        ok = JalaliGrouping.TryParseMonthKey("1403/13", out y, out m);
        Check(!ok && y == 0 && m == 0,
            "jalali2107: TryParseMonthKey failure zeroes outs");
        Check(JalaliGrouping.TryParseMonthKey("１４０３/０７", out y, out m) &&
              y == 1403 && m == 7,
            "jalali2107: TryParseMonthKey accepts fullwidth digits");

        // Excel 1900 serial system incl. the invented 1900-02-29.
        Check(JalaliCalendar.ToExcelSerial(1278, 10, 11) == 1,
            "jalali2107: Excel serial 1 = 1278/10/11 (1900-01-01)");
        Check(JalaliCalendar.ToExcelSerial(1278, 12, 9) == 59,
            "jalali2107: Excel serial 59 = 1278/12/09 (1900-02-28)");
        Check(JalaliCalendar.ToExcelSerial(1278, 12, 10) == 61,
            "jalali2107: Excel serial 61 = 1278/12/10 (1900-03-01, fake Feb 29 skipped)");
        Check(JalaliCalendar.ToExcelSerial(1403, 1, 1) == 45371,
            "jalali2107: Excel serial 45371 = 1403/01/01");
        JalaliCalendar.FromExcelSerial(45371, out y, out m, out d);
        Check(y == 1403 && m == 1 && d == 1,
            "jalali2107: FromExcelSerial round-trips 1403/01/01");
        Check(Throws(() => JalaliCalendar.FromExcelSerial(60, out y, out m, out d)),
            "jalali2107: Excel serial 60 (invented 1900-02-29) rejected");
        Check(Throws(() => JalaliCalendar.ToExcelSerial(1278, 10, 10)),
            "jalali2107: pre-1900 Jalali date has no Excel serial");
        Check(Throws(() => JalaliCalendar.FromExcelSerial(45371.5, out y, out m, out d)),
            "jalali2107: fractional Excel serial rejected (time of day)");
    }

    private static void LocalizedNumberParticles()
    {
        double dv; int iv;
        // A single thousands comma is how Afghan amounts are written:
        // "12,500" AFN must not become 12.5.
        Check(LocalizedNumber.TryParseDouble("1,000", out dv) && dv == 1000,
            "jalali2107: 1,000 parses as 1000 not 1");
        Check(LocalizedNumber.TryParseDouble("12,500", out dv) && dv == 12500,
            "jalali2107: 12,500 parses as 12500 not 12.5");
        Check(LocalizedNumber.TryParseInteger("1,000", out iv) && iv == 1000,
            "jalali2107: integer 1,000 parses as 1000");
        Check(LocalizedNumber.TryParseDouble("۱۲٬۵۰۰", out dv) && dv == 12500,
            "jalali2107: Persian digits + Arabic thousands separator");
        // Decimal comma still works when it cannot be grouping.
        Check(LocalizedNumber.TryParseDouble("5,5", out dv) && dv == 5.5,
            "jalali2107: 5,5 stays decimal comma");
        Check(LocalizedNumber.TryParseDouble("0,500", out dv) && dv == 0.5,
            "jalali2107: 0,500 stays 0.5 (leading zero cannot group)");
        Check(LocalizedNumber.TryParseDouble("1234,500", out dv) && dv == 1234.5,
            "jalali2107: 1234,500 stays decimal (4-digit head cannot group)");
        // European shapes: dot grouping + comma decimal.
        Check(LocalizedNumber.TryParseDouble("1.000,5", out dv) && dv == 1000.5,
            "jalali2107: 1.000,5 parses as 1000.5 not 1.0005");
        Check(LocalizedNumber.TryParseDouble("1.000.000", out dv) && dv == 1000000,
            "jalali2107: 1.000.000 dot grouping parses");
        Check(LocalizedNumber.TryParseDouble("1,000,000.50", out dv) && dv == 1000000.5,
            "jalali2107: 1,000,000.50 still parses");
        // Malformed shapes normalize to null, never to a guess.
        Check(LocalizedNumber.Normalize("--5") == null,
            "jalali2107: Normalize rejects --5");
        Check(LocalizedNumber.Normalize("5.5.5") == null,
            "jalali2107: Normalize rejects 5.5.5");
        Check(LocalizedNumber.Normalize("e5") == null,
            "jalali2107: Normalize rejects e5");
        Check(LocalizedNumber.Normalize("5e") == null,
            "jalali2107: Normalize rejects 5e");
        Check(LocalizedNumber.Normalize("-") == null,
            "jalali2107: Normalize rejects lone sign");
        Check(!LocalizedNumber.TryParseDouble("5-3", out dv),
            "jalali2107: 5-3 is not a number");
    }

    private static void MoneyParticles()
    {
        // Excel ROUND supports negative digits (round to hundreds);
        // Math.Round(decimal,int) does not.
        Check(Safe(() => MoneyMath.RoundExcel(1234.5m, -2)) == 1200m,
            "jalali2107: ROUND(1234.5,-2) = 1200");
        Check(Safe(() => MoneyMath.RoundExcel(1250m, -2)) == 1300m,
            "jalali2107: ROUND(1250,-2) half away from zero = 1300");
        Check(Safe(() => MoneyMath.RoundExcel(-1250m, -2)) == -1300m,
            "jalali2107: ROUND(-1250,-2) = -1300");
        Check(Safe(() => MoneyMath.RoundExcel(1499999m, -3)) == 1500000m,
            "jalali2107: ROUND(1499999,-3) = 1500000");
        Check(MoneyMath.Round(-0.5m, MoneyCurrency.Afn) == -1m &&
              MoneyMath.Round(0.5m, MoneyCurrency.Afn) == 1m,
            "jalali2107: AFN half cases away from zero");
        Check(MoneyMath.Round(0m, MoneyCurrency.Usd) == 0m,
            "jalali2107: USD zero rounds to zero");

        // Currency names as actually typed (Arabic yeh, symbols).
        MoneyCurrency cur;
        Check(MoneyMath.TryParseCurrency("افغاني", out cur) &&
              cur == MoneyCurrency.Afn,
            "jalali2107: currency افغاني (Arabic yeh) is AFN");
        Check(MoneyMath.TryParseCurrency("؋", out cur) &&
              cur == MoneyCurrency.Afn,
            "jalali2107: currency ؋ is AFN");
        Check(MoneyMath.TryParseCurrency("$", out cur) &&
              cur == MoneyCurrency.Usd,
            "jalali2107: currency $ is USD");

        // An out-of-range enum cast must fail closed, not become AFN.
        Check(Throws(() => MoneyMath.Decimals((MoneyCurrency)99)),
            "jalali2107: Decimals rejects invalid currency enum");
        Check(Throws(() => MoneyMath.LabelFa((MoneyCurrency)99)),
            "jalali2107: LabelFa rejects invalid currency enum");
        Check(Throws(() => MoneyMath.Convert(100m, (MoneyCurrency)99,
                MoneyCurrency.Afn, 70m)),
            "jalali2107: Convert rejects invalid currency enum");

        // Allocation: huge weights must not overflow the weight sum;
        // a total beyond long units fails with a clear argument error.
        decimal[] parts = null;
        try { parts = MoneyMath.Allocate(100m,
            new[] { 70000000000000000000000000000m,
                    70000000000000000000000000000m },
            MoneyCurrency.Afn); } catch { }
        Check(parts != null && parts[0] + parts[1] == 100m && parts[0] == 50m,
            "jalali2107: Allocate survives huge equal weights");
        Check(Throws(() => MoneyMath.Allocate(
                10000000000000000000m, new[] { 1m, 1m }, MoneyCurrency.Afn)),
            "jalali2107: Allocate rejects total beyond unit range cleanly");
        decimal[] neg = MoneyMath.Allocate(-100m, new[] { 1m, 1m, 1m },
            MoneyCurrency.Afn);
        Check(neg[0] + neg[1] + neg[2] == -100m,
            "jalali2107: Allocate negative total sums exactly");

        // Pre-existing behaviour pinned against regression.
        double dv; int iv;
        Check(LocalizedNumber.TryParseInteger("5.0", out iv) && iv == 5,
            "jalali2107: regression integer 5.0");
        Check(LocalizedNumber.TryParseInteger("۱٬۰۰۰", out iv) && iv == 1000,
            "jalali2107: regression integer ۱٬۰۰۰");
        Check(LocalizedNumber.TryParseDouble("۵٫۵", out dv) && dv == 5.5,
            "jalali2107: regression ۵٫۵");
        Check(LocalizedNumber.TryParseDouble("1,000.5", out dv) && dv == 1000.5,
            "jalali2107: regression 1,000.5");
        Check(!LocalizedNumber.TryParseDouble("NaN", out dv) &&
              !LocalizedNumber.TryParseDouble("1e999", out dv),
            "jalali2107: regression NaN/overflow rejected");
        Check(MoneyMath.Convert(100m, MoneyCurrency.Usd, MoneyCurrency.Afn, 70m) == 7000m,
            "jalali2107: regression USD->AFN convert");
        Check(JalaliGrouping.AddMonths("1403/06/31", 1) == "1403/07/30",
            "jalali2107: regression AddMonths clamp 31->30");
        string first, last;
        JalaliGrouping.MonthRange(1403, 12, out first, out last);
        Check(last == "1403/12/30", "jalali2107: regression leap Hut range");
        JalaliGrouping.MonthRange(1404, 12, out first, out last);
        Check(last == "1404/12/29", "jalali2107: regression common Hut range");
        Check(JalaliCalendar.AddDays("1403/12/30", 1) == "1404/01/01",
            "jalali2107: regression leap year rollover");
    }
}
