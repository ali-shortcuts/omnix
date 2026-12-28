using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Word/PowerPoint bug hunt 04:07 (continued): pure-validator particles.
// COM behaviour itself needs real Word/PowerPoint (unproven here).
internal static class BughuntWordPpt0407Tests
{
    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string> check)
    {
        // Merge rectangle: supplied-but-invalid must fail, not fall back.
        check(Throws(() => PowerPointFidelity.ValidateMergeRectangle(
            JObject.Parse("{\"startRow\":1.5,\"endColumn\":2}"))),
            "wordppt0407: merge startRow 1.5 rejected, no silent fallback");
        check(Throws(() => PowerPointFidelity.ValidateMergeRectangle(
            JObject.Parse("{\"startRow\":true,\"endColumn\":2}"))),
            "wordppt0407: merge startRow true rejected");
        check(Throws(() => PowerPointFidelity.ValidateMergeRectangle(
            JObject.Parse("{\"startRow\":\"x\",\"endColumn\":2}"))),
            "wordppt0407: merge startRow text rejected");
        var rect = PowerPointFidelity.ValidateMergeRectangle(
            JObject.Parse("{\"startRow\":null,\"endRow\":\"۲\",\"endColumn\":2}"));
        check(rect[0] == 1 && rect[2] == 2,
            "wordppt0407: merge null absent, Persian digit accepted");

        // Group shapes: "01", "+1", 1, "۱" are one shape.
        check(Throws(() => PowerPointFidelity.ValidateGroupShapes(
            JObject.Parse("{\"shapes\":[\"01\",1]}"))),
            "wordppt0407: group duplicate 01 vs 1 rejected");
        check(Throws(() => PowerPointFidelity.ValidateGroupShapes(
            JObject.Parse("{\"shapes\":[\"+2\",\"۲\"]}"))),
            "wordppt0407: group duplicate +2 vs Persian 2 rejected");
        check(PowerPointFidelity.ValidateGroupShapes(
            JObject.Parse("{\"shapes\":[\"Title\",\"Body\"]}")).Length == 2,
            "wordppt0407: group distinct names pass");

        // Null means absent in banding/crop/style validators.
        check(!Throws(() => PowerPointFidelity.ValidateBandingArgs(
            JObject.Parse("{\"horizontal\":true,\"vertical\":null}"))),
            "wordppt0407: banding null flag absent");
        check(!Throws(() => PowerPointFidelity.ValidateCropArgs(
            JObject.Parse("{\"left\":10,\"right\":null}"))),
            "wordppt0407: crop null side absent");
        check(!Throws(() => WordLane.ValidateStyleChanges(
            JObject.Parse("{\"fontSize\":null,\"bold\":true}"))),
            "wordppt0407: style null fontSize absent");
        check(!Throws(() => WordLane.ValidateStyleChanges(
            JObject.Parse("{\"fontSize\":\"۱۴\"}"))),
            "wordppt0407: style Persian-digit fontSize accepted");

        // Bidi ALM + unpaired surrogates are spoofing/corruption.
        check(Throws(() => PowerPointFidelity.ValidatePlainText(
            "a\u061Cb", "text")),
            "wordppt0407: PPT text ALM rejected");
        check(Throws(() => PowerPointFidelity.ValidatePlainText(
            "a\uD800b", "text")),
            "wordppt0407: PPT text unpaired surrogate rejected");
        check(Throws(() => WordLane.CleanField("a\u061Cb", "f", 100, true)),
            "wordppt0407: Word field ALM rejected");
        check(Throws(() => WordLane.CleanField("a\uDC00", "f", 100, true)),
            "wordppt0407: Word field lone low surrogate rejected");
        check(WordLane.CleanField("می‌شود", "f", 100, true).Length > 0,
            "wordppt0407: ZWNJ Dari still legal");

        // MapSafe never splits a surrogate pair.
        string mapped = PowerPointFidelity.MapSafe("ab\U0001F600cd", 3);
        check(mapped == "ab",
            "wordppt0407: MapSafe truncation drops split surrogate");

        // Notes: whitespace-only addition is not content.
        check(Throws(() => PowerPointFidelity.AppendNotesText("x", "  ")),
            "wordppt0407: notes whitespace-only rejected");

        // Word guard index: Persian digits in, bool/float out.
        check(WordLane.GuardIndex(
            JObject.Parse("{\"index\":\"۳\"}"), "index") == 3,
            "wordppt0407: guard index Persian digit accepted");
        check(Throws(() => WordLane.GuardIndex(
            JObject.Parse("{\"index\":true}"), "index")),
            "wordppt0407: guard index bool rejected");
        check(Throws(() => WordLane.GuardIndex(
            JObject.Parse("{\"index\":1.5}"), "index")),
            "wordppt0407: guard index float rejected");
    }
}
