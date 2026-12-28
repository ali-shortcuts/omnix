using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// db0937b (2026-12-25 09:37 Kabul, database/Word/PPT lane):
// pre-existing reds db1107/db0237/db0137 investigated; backlog
// pin-hash first-2000 and header/footer even_page preview.
internal static class BughuntDb0937bTests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }
    private static string Src(string path)
    { return System.IO.File.ReadAllText(path); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;

        // 1. Pin hash must cover the FULL target text: hashing
        // only the first 2000 chars let a different table /
        // selection with the same 2000-char prefix (and same
        // start/shape/count) pass the preview pin, and the
        // 2000 cut could split a surrogate pair.
        string engine = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(!engine.Contains("Substring(0, 2000)"),
            "db0937b: table pin hashes full first-cell text");
        string lane = Src(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        Check(!lane.Contains("BoundedText(table.Cell(1, 1).Range, 2000)") &&
              !lane.Contains("BoundedText(sel.Range, 2000)"),
            "db0937b: apply pin hashes full text, no 2000 bound");

        // 2. even_page/first_page preview honesty: when applying
        // enables Odd/Even (or Different First Page) or the
        // story is linked to previous, the journal snapshot is
        // evidence-only, so preview must not promise Reject.
        Check(WordReview.HeaderFooterIdentityBlocker(
                false, "header.even_page", false, false) != null &&
              WordReview.HeaderFooterIdentityBlocker(
                false, "header.even_page", false, true) == null,
            "db0937b: even_page identity blocker tracks odd/even");
        int reviewAt = engine.IndexOf("private static WritePreview ReviewPreview",
            StringComparison.Ordinal);
        string review = reviewAt < 0 ? "" :
            engine.Substring(reviewAt, Math.Min(3000,
                engine.Length - reviewAt));
        Check(review.Contains("HeaderFooterIdentityBlocker"),
            "db0937b: header/footer preview includes identity blocker");

        // 3. db1107 numeric-code snapshot, current contract:
        // lookup onto a numeric field is refused (text keys
        // never match), but a text item + snapshotFrom onto a
        // numeric matchField must parse and must NOT fill the
        // price for text "123" vs numeric code 123.
        string json =
            "{\"title\":\"فروشگاه\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"code\",\"label\":\"کود جنس\",\"type\":\"number\"}," +
            "{\"key\":\"sell_price\",\"label\":\"نرخ فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"code\":123,\"sell_price\":500}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"نمبر\",\"type\":\"id\"}," +
            "{\"key\":\"item\",\"label\":\"کود جنس\",\"type\":\"text\"}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش (افغانی)\"," +
            "\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\"," +
            "\"matchField\":\"code\",\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"item\":\"123\"}]}]}";
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        // Snapshot needs a lookup into goods, and a lookup onto
        // the numeric code is refused: the numeric-code path is
        // fail-closed with a fix message, never a silent blank.
        Check(spec == null && errors.Any(e =>
                e.Contains("lookup field")),
            "db0937b: numeric-code snapshot refused fail-closed",
            string.Join("; ", errors));

        // 4. Journal reds db0237/db0137: DocumentKey guard
        // (db2207) is intentional; SlideId + DocumentKey is
        // reversible, either missing is not. Kind 14
        // (PowerPointSlideMove, 2026-12-24) is legitimate.
        var kinds = Enum.GetValues(typeof(JournalRevertKind))
            .Cast<JournalRevertKind>().Select(k => (int)k).ToArray();
        Check(kinds.Max() == 14 && kinds.Length == 15,
            "db0937b: journal kinds 0..14 (14 = slide move)",
            string.Join(",", kinds));
        var notes = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\Docs\Deck.pptx"),
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.PowerPointNotesText,
                SlideId = 256, BeforeText = "a", AfterText = "b"
            }
        };
        Check(notes.Reversible,
            "db0937b: notes revert with SlideId+DocumentKey reversible");
        notes.DocumentKey = null;
        Check(!notes.Reversible,
            "db0937b: notes revert without DocumentKey not reversible");

        // 5. Fresh Jalali edges: leap Esfand + serial roundtrip.
        int y, m, d;
        Check(JalaliCalendar.TryParse("1403/12/30", out y, out m, out d) &&
              !JalaliCalendar.TryParse("1404/12/30", out y, out m, out d),
            "db0937b: Jalali leap Esfand 30 only in leap year");
        double serial = JalaliCalendar.ToExcelSerial(1403, 12, 30);
        JalaliCalendar.FromExcelSerial(serial, out y, out m, out d);
        Check(y == 1403 && m == 12 && d == 30,
            "db0937b: Jalali Excel serial roundtrip leap day",
            y + "/" + m + "/" + d);
    }
}
