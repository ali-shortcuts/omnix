using System;
using OMNIX.Core.Context;

// Round-3 HOSTS area: pure-logic guards behind the COM adapters/capability
// engines (worksheet-name rules, unqualified A1 address rejection so a
// capability write cannot be retargeted to another sheet, worksheet.move
// index math). COM behaviour itself needs real Office and is not claimed here.
// Wiring: parent adds this file + src/OMNIX.Core/Context/ContextModels.cs
// (standalone, no COM) to the test project and calls Run(Check, Eq).
internal static class Round3HostTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;

        // Worksheet names
        Check(HostGuards.IsValidWorksheetName("Data"), "host: plain sheet name valid");
        Check(HostGuards.IsValidWorksheetName("تانگ تیل"), "host: Dari sheet name valid");
        Check(!HostGuards.IsValidWorksheetName(""), "host: empty sheet name invalid");
        Check(!HostGuards.IsValidWorksheetName("   "), "host: blank sheet name invalid");
        Check(!HostGuards.IsValidWorksheetName(new string('x', 32)), "host: 32-char sheet name invalid");
        Check(HostGuards.IsValidWorksheetName(new string('x', 31)), "host: 31-char sheet name valid");
        Check(!HostGuards.IsValidWorksheetName("A/B"), "host: slash sheet name invalid");
        Check(!HostGuards.IsValidWorksheetName("A:B"), "host: colon sheet name invalid");
        Check(!HostGuards.IsValidWorksheetName("History"), "host: reserved History invalid");
        Check(!HostGuards.IsValidWorksheetName(null), "host: null sheet name invalid");

        // Unqualified A1 addresses
        Check(HostGuards.IsUnqualifiedRangeAddress("A1"), "host: A1 valid");
        Check(HostGuards.IsUnqualifiedRangeAddress("$A$1:$F$50"), "host: $A$1:$F$50 valid");
        Check(HostGuards.IsUnqualifiedRangeAddress("A:A"), "host: whole column valid");
        Check(HostGuards.IsUnqualifiedRangeAddress("1:1"), "host: whole row valid");
        Check(HostGuards.IsUnqualifiedRangeAddress("XFD1048576"), "host: last cell valid");
        Check(!HostGuards.IsUnqualifiedRangeAddress("Other!A1"), "host: sheet-qualified rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("'My Sheet'!A1"), "host: quoted sheet-qualified rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("[Book2]Sheet1!A1"), "host: workbook-qualified rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("Sales2024"), "host: defined name rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("Table1[Amount]"), "host: structured ref rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("A1,B2"), "host: multi-area union rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("A1#"), "host: spill ref rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress(""), "host: empty address rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress(null), "host: null address rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("A"), "host: lone column rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("1"), "host: lone row rejected");
        Check(!HostGuards.IsUnqualifiedRangeAddress("A1:B2:C3"), "host: triple range rejected");

        // Worksheet move index math: -1 = already there, 0 = after last,
        // otherwise the Move(Before:) index.
        Eq(-1, HostGuards.WorksheetMoveBeforeIndex(2, 2, 4), "host: move to same position is no-op");
        Eq(4, HostGuards.WorksheetMoveBeforeIndex(1, 3, 4), "host: move right lands on target");
        Eq(2, HostGuards.WorksheetMoveBeforeIndex(4, 2, 4), "host: move left lands on target");
        Eq(0, HostGuards.WorksheetMoveBeforeIndex(1, 4, 4), "host: move to last uses After");
        Eq(1, HostGuards.WorksheetMoveBeforeIndex(4, 1, 4), "host: move to first");
        Eq(-1, HostGuards.WorksheetMoveBeforeIndex(1, 1, 1), "host: single sheet no-op");
    }
}
