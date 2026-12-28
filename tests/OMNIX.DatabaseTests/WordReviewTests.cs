using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Tools;

// Word tracked-changes review list + snapshot gaps (find/replace,
// header/footer, accept/reject): pure simulation/formatting/journal
// policy. COM capture/revert needs real Word (unproven here).
internal static class WordReviewTests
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

        // --- revision type names ---
        Eq("insert", WordReview.TypeName(1), "wordreview: type insert");
        Eq("delete", WordReview.TypeName(2), "wordreview: type delete");
        Eq("replace", WordReview.TypeName(9), "wordreview: type replace");
        Eq("type-99", WordReview.TypeName(99), "wordreview: unknown type keeps number");

        // --- review list formatting ---
        string empty = WordReview.FormatReviewList(null, 0, false);
        Check(empty.Contains("0 revision(s)") && empty.Contains("OFF"),
            "wordreview: empty list states count and track state", empty);
        var revisions = new List<WordRevisionInfo>
        {
            new WordRevisionInfo { Index = 1, Type = "insert", Author = "Ali",
                DateText = "2026-12-21 09:00", Start = 10, End = 15,
                Story = "main", Text = "hello\rworld" },
            new WordRevisionInfo { Index = 2, Type = "delete", Author = "Ali",
                Start = 20, End = 24, Story = "primaryheader", Text = "old" },
            new WordRevisionInfo { Index = 3, Type = "insert", Author = "Sara",
                Start = 30, End = 31, Story = "main", Text = "x" }
        };
        string list = WordReview.FormatReviewList(revisions, 3, true);
        Check(list.Contains("3 revision(s)") && list.Contains("ON"),
            "wordreview: list header", list);
        Check(list.Contains("insert=2") && list.Contains("delete=1"),
            "wordreview: counts by type", list);
        Check(list.Contains("Ali=2") && list.Contains("Sara=1"),
            "wordreview: counts by author", list);
        Check(list.Contains("#1 insert by Ali") && list.Contains("chars 10-15"),
            "wordreview: revision line", list);
        Check(list.Contains("hello¶world") && !list.Contains("hello\rworld"),
            "wordreview: paragraph mark visible, single line", list);
        Check(list.Contains("story=primaryheader"),
            "wordreview: non-main story named", list);
        string capped = WordReview.FormatReviewList(revisions, 80, true);
        Check(capped.Contains("77 more revision(s) not listed"),
            "wordreview: cap footer is honest", capped);
        Check(capped.Contains("counts cover the first 3 listed"),
            "wordreview: partial counts labelled", capped);
        string longText = WordReview.FormatReviewList(new List<WordRevisionInfo>
        {
            new WordRevisionInfo { Index = 1, Type = "insert", Start = 0, End = 500,
                Text = new string('a', 500) }
        }, 1, false);
        Check(longText.Length < 400, "wordreview: revision text bounded", longText);

        // --- header/footer story mapping ---
        Eq("primaryheader", WordReview.HeaderFooterStory("header.set"),
            "wordreview: header.set story");
        Eq("firstpagefooter", WordReview.HeaderFooterStory(" Footer.First_Page "),
            "wordreview: footer.first_page story normalized");
        Eq(null, WordReview.HeaderFooterStory("review.accept_all"),
            "wordreview: non-header capability has no story");

        // --- find/replace simulation ---
        var plan = WordReview.SimulateFindReplace(
            "cat Cat CAT scatter", "cat", "dog", false, false);
        Eq(4, plan.MatchCount, "findreplace: case-insensitive count");
        Eq("dog dog dog sdogter", plan.AfterText, "findreplace: after text");
        // Cat/CAT casing cannot be restored by writing "cat" back.
        Check(!plan.Reversible &&
              plan.NotReversibleReason.Contains("casing"),
            "findreplace: casing variants not reversible",
            plan.NotReversibleReason);
        Check(WordReview.SimulateFindReplace(
                "cat scatter cat", "cat", "dog", false, false).Reversible,
            "findreplace: plain plan reversible");
        Eq("0,4,8,13", string.Join(",", plan.AfterPositions),
            "findreplace: after positions");

        plan = WordReview.SimulateFindReplace("cat Cat CAT", "cat", "dog", true, false);
        Eq(1, plan.MatchCount, "findreplace: match case count");

        plan = WordReview.SimulateFindReplace(
            "cat scatter cat. cat_cat", "cat", "dog", false, true);
        Eq(2, plan.MatchCount, "findreplace: whole word excludes scatter/underscore");

        plan = WordReview.SimulateFindReplace("کتاب کتابها کتاب", "کتاب", "دفتر", false, true);
        Eq(2, plan.MatchCount, "findreplace: whole word Dari boundaries");

        plan = WordReview.SimulateFindReplace("aaaa", "aa", "b", false, false);
        Eq(2, plan.MatchCount, "findreplace: non-overlapping left-to-right");
        Eq("bb", plan.AfterText, "findreplace: non-overlapping after");

        plan = WordReview.SimulateFindReplace("a a", "a", "aa", false, false);
        Eq("aa aa", plan.AfterText, "findreplace: replacement containing find");
        Eq("0,3", string.Join(",", plan.AfterPositions),
            "findreplace: positions when replacement grows");

        plan = WordReview.SimulateFindReplace("x cat y cat", "cat", "", false, false);
        Eq("x  y ", plan.AfterText, "findreplace: empty replacement");
        Check(plan.Reversible, "findreplace: deletion reversible via positions");
        Eq("2,5", string.Join(",", plan.AfterPositions),
            "findreplace: deletion positions");

        plan = WordReview.SimulateFindReplace("hello", "zzz", "q", false, false);
        Eq(0, plan.MatchCount, "findreplace: no matches counted");
        Check(!plan.Reversible && plan.NotReversibleReason.Contains("no matches"),
            "findreplace: no-match not reversible", plan.NotReversibleReason);

        plan = WordReview.SimulateFindReplace("hello", "hello", "hello", false, false);
        Check(!plan.Reversible, "findreplace: identical find/replace not reversible");

        plan = WordReview.SimulateFindReplace("a b", "a", "x^py", false, false);
        Check(!plan.Reversible && plan.NotReversibleReason.Contains("^ codes"),
            "findreplace: ^ codes not reversible", plan.NotReversibleReason);

        plan = WordReview.SimulateFindReplace("a b", "a", "x\ry", false, false);
        Check(!plan.Reversible, "findreplace: paragraph mark not reversible");

        plan = WordReview.SimulateFindReplace("hello", "", "q", false, false);
        Eq(0, plan.MatchCount, "findreplace: empty find safe");
        Check(!plan.Reversible, "findreplace: empty find not reversible");

        plan = WordReview.SimulateFindReplace(
            string.Join(" ", Enumerable.Repeat("x", WordReview.MaxSnapshotMatches + 1)),
            "x", "y", false, false);
        Eq(WordReview.MaxSnapshotMatches + 1, plan.MatchCount,
            "findreplace: over-cap matches still counted for preview");
        Check(!plan.Reversible, "findreplace: over-cap not reversible");

        plan = WordReview.SimulateFindReplace("a\rb\rc", "^p", " ", false, false);
        Check(!plan.MatchCountReliable && !plan.Reversible,
            "findreplace: ^p find count unreliable, preview must say unknown");
        plan = WordReview.SimulateFindReplace("cat cat", "cat", "x^py", false, false);
        Check(plan.MatchCountReliable && plan.MatchCount == 2,
            "findreplace: ^ code in replace keeps count reliable");
        // Whole word: ZWNJ and combining marks are inside the word.
        plan = WordReview.SimulateFindReplace(
            "می\u200Cشود می شود", "می", "نمی", false, true);
        Eq(1, plan.MatchCount,
            "findreplace: whole word does not match before ZWNJ");
        plan = WordReview.SimulateFindReplace(
            "ک\u0650تاب تاب", "تاب", "دفتر", false, true);
        Eq(1, plan.MatchCount,
            "findreplace: whole word does not match inside diacritic word");

        // Guard hash: stable, content-sensitive.
        Eq(WordReview.GuardHash("abc"), WordReview.GuardHash("abc"),
            "findreplace: guard hash stable");
        Check(WordReview.GuardHash("abc") != WordReview.GuardHash("abd"),
            "findreplace: guard hash sensitive");

        // --- journal policy for the new snapshot kinds ---
        var header = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\docs\letter.docx"),
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.WordHeaderFooterText,
                WordSectionIndex = 2, WordStory = "primaryheader",
                WordHeaderFooterFormatVerified = true,
                WordHeaderFooterBeforeFormat = "fmt-old",
                WordHeaderFooterAfterFormat = "fmt-new",
                BeforeText = "old", AfterText = "new"
            }
        };
        Check(header.Reversible, "journal: header snapshot reversible");
        Check(!header.Snapshot.ForPartialFailure().Truncated,
            "journal: header partial-failure stays guarded-reversible");
        header.Snapshot.AfterText = null;
        Check(header.Snapshot.ForPartialFailure().Truncated,
            "journal: header without after-text disabled on partial failure");

        var findReplace = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\docs\letter.docx"),
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.WordFindReplace,
                BeforeText = "cat", AfterText = "dog",
                WordOccurrences = new List<int> { 0, 4 },
                WordGuardHash = WordReview.GuardHash("dog dog"),
                WordGuardLength = 7
            }
        };
        Check(findReplace.Reversible, "journal: find/replace snapshot reversible");
        var partial = findReplace.Snapshot.ForPartialFailure();
        Check(!partial.Truncated && partial.WordOccurrences.Count == 2 &&
              partial.WordGuardHash == findReplace.Snapshot.WordGuardHash,
            "journal: find/replace partial-failure keeps guard");
        findReplace.Snapshot.WordGuardHash = null;
        Check(findReplace.Snapshot.ForPartialFailure().Truncated,
            "journal: find/replace without guard disabled on partial failure");

        var manyOccurrences = new JournalEntry
        {
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.WordFindReplace,
                BeforeText = "x", AfterText = "y",
                WordOccurrences = Enumerable
                    .Range(0, WordReview.MaxSnapshotMatches + 5).ToList(),
                WordGuardHash = WordReview.GuardHash("y"),
                WordGuardLength = 1
            }
        };
        ChangeJournalStore.Prepare(manyOccurrences);
        Check(manyOccurrences.Snapshot.Truncated &&
              manyOccurrences.Snapshot.WordOccurrences.Count ==
                  WordReview.MaxSnapshotMatches,
            "journal: occurrence cap truncates snapshot");

        // --- targeting + risk tiers ---
        Eq("Selection (accept revisions)",
            WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability,
                "{\"capability\":\"review.accept_selection\",\"args\":{}}").Label,
            "targeting: accept_selection scope label");
        Eq("Document (track changes on/off)",
            WriteTargeting.Derive("Word", ToolNames.ExecuteOfficeCapability,
                "{\"capability\":\"review.track_changes\",\"args\":{\"enabled\":true}}").Label,
            "targeting: track_changes scope label");
        Check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                ToolNames.ExecuteOfficeCapability,
                "{\"capability\":\"review.reject_selection\"}"),
            "risk: reject_selection confirms even in Edit");
        Check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                ToolNames.ExecuteOfficeCapability,
                "{\"capability\":\"header.first_page\",\"args\":{\"text\":\"x\"}}"),
            "risk: header.first_page confirms even in Edit");
    }
}
