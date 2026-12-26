using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OMNIX.Core.Tools
{
    /// <summary>One tracked change, as read from Word's Revisions collection.
    /// Pure data: the COM adapter fills it, the formatter below renders the
    /// review list the model/user see before any accept/reject.</summary>
    public sealed class WordRevisionInfo
    {
        public int Index;          // 1-based, document order
        public string Type;        // insert|delete|replace|... (TypeName)
        public string Author;
        public string DateText;    // invariant, as Word reported it
        public int Start;          // char offset in its story
        public int End;
        public string Story;       // main|primaryheader|... or null
        public string Text;        // revision range text (may be capped by caller)
        public string TextHash;    // hash of the FULL range text, chunked by caller
    }

    /// <summary>One read of the document's tracked changes for the pane
    /// review list: total count (may exceed the listed cap), whether
    /// Track Changes is on, and the bounded revision rows.</summary>
    public sealed class WordReviewSnapshot
    {
        public int TotalCount;
        public bool TrackChangesOn;
        public List<WordRevisionInfo> Revisions = new List<WordRevisionInfo>();
    }

    /// <summary>
    /// Deterministic Word review helpers: the tracked-changes list, and a
    /// find/replace simulation used both for the approval preview (exact
    /// match count) and for the journal snapshot (occurrence positions in
    /// the after-text plus a hash guard of the whole expected after-text,
    /// so a revert can prove the document is still exactly as OMNIX left
    /// it before touching anything). Pure logic; COM stays in the adapter.
    /// </summary>
    public static class WordReview
    {
        public const int MaxListedRevisions = 50;
        public const int MaxRevisionTextChars = 120;
        public const int MaxFindChars = 255;        // Word's own Find limit
        public const int MaxReplaceSnapshotChars = 20000;
        public const int MaxSnapshotMatches = 500;
        /// <summary>Above this main-story size OMNIX does not materialize the
        /// whole text to count matches / build a snapshot; the preview says
        /// so instead of pausing Word on a huge document.</summary>
        public const int MaxSimulatedChars = 2000000;

        /// <summary>WdRevisionType value to a stable lowercase name. Unknown
        /// values keep their number instead of being mislabelled.</summary>
        public static string TypeName(int wdRevisionType)
        {
            switch (wdRevisionType)
            {
                case 0: return "none";
                case 1: return "insert";
                case 2: return "delete";
                case 3: return "property";
                case 4: return "paragraph-number";
                case 5: return "display-field";
                case 6: return "reconciled-insert";
                case 7: return "reconciled-delete";
                case 8: return "style";
                case 9: return "replace";
                case 10: return "paragraph-property";
                case 11: return "table-property";
                case 12: return "section-property";
                case 13: return "style-definition";
                case 14: return "moved-from";
                case 15: return "moved-to";
                case 16: return "cell-insertion";
                case 17: return "cell-deletion";
                case 18: return "cell-merge";
                case 19: return "conflict-insert";
                case 20: return "conflict-delete";
                default: return "type-" + wdRevisionType;
            }
        }

        /// <summary>Single-line, control-char-free rendering of revision /
        /// header text for lists and previews. Paragraph marks stay visible
        /// as ¶ so an empty-looking revision is not mistaken for no text.</summary>
        public static string OneLine(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, maxChars + 8));
            foreach (char c in text)
            {
                if (c == '\r' || c == '\n') sb.Append('¶');
                else if (c == '\t') sb.Append(' ');
                else if (c == '\a') sb.Append('¤'); // table cell mark
                else if (c == '\u200C' || c == '\u200D') sb.Append(c);
                else if (!char.IsControl(c) &&
                    CharUnicodeInfo.GetUnicodeCategory(c) !=
                        UnicodeCategory.Format) sb.Append(c);
                if (sb.Length > maxChars) break;
            }
            string value = sb.ToString();
            if (value.Length > maxChars)
                value = ChangeJournalStore.Cap(value, maxChars);
            return value;
        }

        /// <summary>
        /// The review list: header with total + counts by type/author, then
        /// one bounded line per revision. <paramref name="totalCount"/> is
        /// Word's full Revisions.Count; <paramref name="revisions"/> may be
        /// only the first <see cref="MaxListedRevisions"/> of them, which the
        /// footer states honestly instead of implying completeness.
        /// </summary>
        public static string FormatReviewList(
            IList<WordRevisionInfo> revisions, int totalCount, bool trackChanges)
        {
            revisions = revisions ?? new List<WordRevisionInfo>();
            var sb = new StringBuilder();
            sb.Append("Tracked changes: ").Append(totalCount)
              .Append(" revision(s); Track Changes is ")
              .Append(trackChanges ? "ON" : "OFF").Append('.');
            if (totalCount == 0) return sb.ToString();
            if (revisions.Count > 0)
            {
                sb.AppendLine();
                sb.Append("By type: ").Append(Counts(revisions.Select(r => r.Type)));
                sb.AppendLine();
                sb.Append("By author: ").Append(Counts(revisions.Select(r =>
                    string.IsNullOrWhiteSpace(r.Author) ? "(unknown)" : r.Author.Trim())));
                if (revisions.Count < totalCount)
                    sb.Append(" (counts cover the first ").Append(revisions.Count)
                      .Append(" listed)");
            }
            foreach (var r in revisions)
            {
                sb.AppendLine();
                sb.Append('#').Append(r.Index).Append(' ').Append(r.Type ?? "type-?");
                if (!string.IsNullOrWhiteSpace(r.Author))
                    sb.Append(" by ").Append(OneLine(r.Author.Trim(), 60));
                if (!string.IsNullOrWhiteSpace(r.DateText))
                    sb.Append(" ").Append(OneLine(r.DateText.Trim(), 40));
                if (!string.IsNullOrEmpty(r.Story) && r.Story != "main")
                    sb.Append(" story=").Append(r.Story);
                sb.Append(" chars ").Append(r.Start).Append('-').Append(r.End);
                // Identity guard for review.accept_one/reject_one: pass
                // this key back so a shifted index cannot decide the
                // wrong revision.
                sb.Append(" key=").Append(RevisionKey(r));
                string text = OneLine(r.Text, MaxRevisionTextChars);
                if (text.Length > 0) sb.Append(" \"").Append(text).Append('"');
            }
            if (revisions.Count < totalCount)
            {
                sb.AppendLine();
                sb.Append("…and ").Append(totalCount - revisions.Count)
                  .Append(" more revision(s) not listed.");
            }
            return sb.ToString();
        }

        /// <summary>Stable identity fingerprint of one revision (type,
        /// author, date, story, char range, text hash). Revision indexes
        /// shift as soon as any revision is accepted/rejected or the
        /// document is edited, so a per-revision accept/reject must prove
        /// the revision now at that index is still the one the user saw
        /// in the review list before touching it.</summary>
        public static string RevisionKey(WordRevisionInfo revision)
        {
            if (revision == null) return "";
            // Length-prefixed parts: a plain "|" join let author/type
            // values containing "|" collide two different revisions
            // onto one identity key.
            var parts = new[]
            {
                revision.Type ?? "", (revision.Author ?? "").Trim(),
                revision.DateText ?? "", revision.Story ?? "main",
                revision.Start.ToString(CultureInfo.InvariantCulture),
                revision.End.ToString(CultureInfo.InvariantCulture),
                // Full-text hash when the caller computed one: Text
                // is capped at 400 chars for display, so two
                // revisions differing only after char 400 shared a
                // key and the guard accepted the wrong revision.
                revision.TextHash ?? GuardHash(revision.Text ?? "")
            };
            string material = string.Join("|", parts.Select(p =>
                p.Length.ToString(CultureInfo.InvariantCulture) + ":" + p));
            return GuardHash(material).Substring(0, 32);
        }

        /// <summary>True when <paramref name="expectedKey"/> is absent
        /// (caller accepts index-only targeting, e.g. the model naming a
        /// revision from a just-read list) or matches this revision.</summary>
        public static bool MatchesKey(WordRevisionInfo revision, string expectedKey)
        {
            if (string.IsNullOrWhiteSpace(expectedKey)) return revision != null;
            return revision != null && string.Equals(
                RevisionKey(revision), expectedKey.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>fa/en label for a revision type name (review list
        /// rows). Unknown types keep their stable name in both languages
        /// instead of being mislabelled.</summary>
        public static string TypeLabel(string type, bool persian)
        {
            if (!persian) return type ?? "type-?";
            switch ((type ?? "").Trim().ToLowerInvariant())
            {
                case "insert": return "درج";
                case "delete": return "حذف";
                case "replace": return "جایگزینی";
                case "property":
                case "paragraph-property":
                case "table-property":
                case "section-property": return "تغییر ویژگی";
                case "style":
                case "style-definition": return "تغییر سبک";
                case "moved-from": return "انتقال از";
                case "moved-to": return "انتقال به";
                case "cell-insertion": return "درج خانه";
                case "cell-deletion": return "حذف خانه";
                case "cell-merge": return "ادغام خانه";
                case "paragraph-number": return "شمارهٔ بند";
                case "display-field": return "فیلد";
                default: return type ?? "type-?";
            }
        }

        /// <summary>One review-list row, fa or en: "#3 درج — Ali —
        /// 2026-12-21 09:00 — «متن»". The quoted revision text is the
        /// document's own words (bidi-isolated by the UI layer); author
        /// and date stay verbatim.</summary>
        public static string RowText(WordRevisionInfo revision, bool persian)
        {
            if (revision == null) return "";
            var sb = new StringBuilder();
            sb.Append('#').Append(revision.Index).Append(' ')
              .Append(TypeLabel(revision.Type, persian));
            if (!string.IsNullOrWhiteSpace(revision.Author))
                sb.Append(" — ").Append(OneLine(revision.Author.Trim(), 60));
            if (!string.IsNullOrWhiteSpace(revision.DateText))
                sb.Append(" — ").Append(OneLine(revision.DateText.Trim(), 40));
            if (!string.IsNullOrEmpty(revision.Story) && revision.Story != "main")
                sb.Append(" — ").Append(revision.Story);
            string text = OneLine(revision.Text, MaxRevisionTextChars);
            if (text.Length > 0)
                sb.Append(persian ? " «" : " \"").Append(text)
                  .Append(persian ? "»" : "\"");
            return sb.ToString();
        }

        private static string Counts(IEnumerable<string> values)
        {
            var groups = values
                .GroupBy(v => v ?? "(unknown)", StringComparer.Ordinal)
                .Select(g => new { Name = g.Key, Count = g.Count() })
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Name, StringComparer.Ordinal)
                .ToList();
            return string.Join(", ", groups.Select(g => g.Name + "=" + g.Count).ToArray());
        }

        /// <summary>Header/footer capability to the story it writes, or null.
        /// The story name is what the journal snapshot stores so a revert
        /// resolves the same header/footer instead of the main story (whose
        /// offsets would point at unrelated body text).</summary>
        public static string HeaderFooterStory(string capability)
        {
            switch ((capability ?? "").Trim().ToLowerInvariant())
            {
                case "header.set": return "primaryheader";
                case "footer.set": return "primaryfooter";
                case "header.first_page": return "firstpageheader";
                case "footer.first_page": return "firstpagefooter";
                case "header.even_page": return "evenheader";
                case "footer.even_page": return "evenfooter";
                default: return null;
            }
        }

        /// <summary>The exact header/footer text apply will land.
        /// ALL six stories go through WordLane.CleanField (trimmed,
        /// 2000-char cap, control/bidi-free): primary/first-page
        /// used to land verbatim, so unlimited length and bidi-
        /// override spoofing that even-page refuses entered the
        /// header, and preview showed only its first 600 chars.
        /// Preview and the journal AfterText must store THIS text.</summary>
        public static string AppliedHeaderFooterText(string capability,
            string text)
        {
            return WordLane.CleanField(text ?? "", "text", 2000, false);
        }

        /// <summary>Surrounding-text anchor for a WordRangeText
        /// revert: up to 64 chars either side of the target range in
        /// the BEFORE document. The after-text alone cannot prove
        /// identity — an identical user paragraph shifted onto the
        /// stored offset (or any offset, when after-text is empty)
        /// passed the guard and Reject clobbered the user's text.</summary>
        public const int AnchorChars = 64;

        public static void CaptureAnchors(string documentText, int start,
            int length, out string anchorBefore, out string anchorAfter)
        {
            string text = documentText ?? "";
            int from = Math.Max(0, Math.Min(start, text.Length));
            int beforeFrom = Math.Max(0, from - AnchorChars);
            anchorBefore = text.Substring(beforeFrom, from - beforeFrom);
            int afterFrom = Math.Min(text.Length,
                Math.Max(from, from + Math.Max(0, length)));
            anchorAfter = text.Substring(afterFrom,
                Math.Min(AnchorChars, text.Length - afterFrom));
        }

        /// <summary>True when the live document still carries the
        /// captured anchors around [start, start+afterLength). A
        /// null anchor is a legacy entry: identity is unprovable
        /// for an empty after-text, so that refuses; a non-empty
        /// exact after-text keeps the legacy guard.</summary>
        public static bool AnchorMatches(string documentText, int start,
            string afterText, string anchorBefore, string anchorAfter)
        {
            string text = documentText ?? "";
            string after = afterText ?? "";
            if (anchorBefore == null && anchorAfter == null)
                return after.Length > 0;
            if (start < 0 || start + after.Length > text.Length)
                return false;
            string before = anchorBefore ?? "";
            if (start < before.Length ||
                !string.Equals(text.Substring(start - before.Length,
                        before.Length), before, StringComparison.Ordinal))
                return false;
            string following = anchorAfter ?? "";
            int afterEnd = start + after.Length;
            if (afterEnd + following.Length > text.Length ||
                !string.Equals(text.Substring(afterEnd, following.Length),
                    following, StringComparison.Ordinal))
                return false;
            return true;
        }

        public sealed class FindReplacePlan
        {
            public int MatchCount;
            /// <summary>False when the literal simulation cannot count
            /// Word's matches (find carries ^ codes or structural marks
            /// Word interprets, e.g. ^p matches paragraph marks the
            /// literal text does not contain). The preview must say the
            /// count is unknown instead of showing a wrong exact count
            /// for the user to approve.</summary>
            public bool MatchCountReliable = true;
            public string AfterText;              // simulated main-story text
            public List<int> AfterPositions;      // occurrence starts in AfterText
            /// <summary>True only when a journal revert can be proven safe:
            /// plain text (no Word ^ codes / paragraph marks), bounded
            /// matches, so occurrence positions + guard hash describe the
            /// exact after-state.</summary>
            public bool Reversible;
            public string NotReversibleReason;    // null when Reversible
        }

        /// <summary>
        /// Simulate Word's ReplaceAll on the main story: non-overlapping,
        /// left-to-right, wildcards/sounds-like/all-word-forms OFF (Apply
        /// sets those explicitly — the Find object otherwise inherits the
        /// user's last Find-dialog settings). Case-insensitive matching is
        /// ordinal-ignore-case; Word's linguistic folding can differ for
        /// exotic Latin, which the revert guard hash catches (revert then
        /// refuses instead of guessing). Whole-word boundaries are
        /// non-letter/digit/underscore, Word's approximation for the
        /// scripts OMNIX targets (Latin + Dari/Arabic letters).
        /// </summary>
        public static FindReplacePlan SimulateFindReplace(
            string beforeText, string find, string replace,
            bool matchCase, bool wholeWord)
        {
            beforeText = beforeText ?? "";
            find = find ?? "";
            replace = replace ?? "";
            var plan = new FindReplacePlan
            {
                AfterText = beforeText,
                AfterPositions = new List<int>()
            };
            string reason = null;
            if (find.Length == 0) reason = "find is empty";
            else if (find.Length > MaxFindChars)
                reason = "find exceeds Word's " + MaxFindChars + "-character limit";
            else if (string.Equals(find, replace, StringComparison.Ordinal))
                reason = "find and replace are identical (no change to revert)";
            else if (find.IndexOf('^') >= 0 || replace.IndexOf('^') >= 0)
                reason = "Word ^ codes (e.g. ^p, ^&) cannot be snapshotted exactly";
            else if (HasStructuralMark(find) || HasStructuralMark(replace))
                reason = "paragraph/cell/section marks cannot be snapshotted exactly";
            else if (replace.Length > MaxReplaceSnapshotChars)
                reason = "replacement exceeds the journal snapshot cap";
            if (find.IndexOf('^') >= 0 || HasStructuralMark(find))
                plan.MatchCountReliable = false;
            if (find.Length == 0) { plan.NotReversibleReason = reason; return plan; }

            var comparison = matchCase
                ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            // Count first, materialize only a journal-sized result:
            // building the after-text unconditionally let a preview
            // allocate matches x replacement chars (100k matches x a
            // 20k replacement = a 2-billion-char string) before the
            // >500-match non-reversible reason was even computed.
            var beforePositions = new List<int>();
            int cursor = 0;
            bool casingVariant = false;
            while (cursor <= beforeText.Length - find.Length)
            {
                int hit = beforeText.IndexOf(find, cursor, comparison);
                if (hit < 0) break;
                if (wholeWord && !IsWholeWord(beforeText, hit, find.Length))
                {
                    cursor = hit + 1;
                    continue;
                }
                if (beforePositions.Count <= MaxSnapshotMatches)
                    beforePositions.Add(hit);
                // Reject writes the literal find string back at every
                // occurrence: a case-insensitive match whose casing
                // differs (Cat/CAT for find=cat) would be destroyed.
                if (!matchCase && !string.Equals(
                        beforeText.Substring(hit, find.Length), find,
                        StringComparison.Ordinal))
                    casingVariant = true;
                plan.MatchCount++;
                cursor = hit + find.Length;
            }
            long projected = (long)beforeText.Length +
                (long)plan.MatchCount * (replace.Length - find.Length);
            if (plan.MatchCount <= MaxSnapshotMatches &&
                projected <= MaxSimulatedChars)
            {
                var after = new StringBuilder(beforeText.Length);
                int from = 0;
                foreach (int hit in beforePositions)
                {
                    after.Append(beforeText, from, hit - from);
                    plan.AfterPositions.Add(after.Length);
                    after.Append(replace);
                    from = hit + find.Length;
                }
                after.Append(beforeText, from, beforeText.Length - from);
                plan.AfterText = after.ToString();
            }
            if (reason == null && casingVariant)
                reason = "case-insensitive matches have differing casing " +
                    "that Reject cannot restore exactly";
            if (reason == null && plan.MatchCount == 0)
                reason = "no matches (nothing would change)";
            if (reason == null && plan.MatchCount > MaxSnapshotMatches)
                reason = "more than " + MaxSnapshotMatches + " matches";
            if (reason == null && projected > MaxSimulatedChars)
                reason = "the replaced text would exceed the journal snapshot cap";
            plan.Reversible = reason == null;
            plan.NotReversibleReason = reason;
            return plan;
        }

        private static bool HasStructuralMark(string text)
        {
            foreach (char c in text)
                if (c == '\r' || c == '\n' || c == '\a' || c == '\v' || c == '\f')
                    return true;
            return false;
        }

        private static bool IsWholeWord(string text, int start, int length)
        {
            // Code-point aware: an astral letter (surrogate pair)
            // beside the match is part of the word; its halves alone
            // are neither letter nor mark, so char checks read them
            // as boundaries and matched inside a word.
            if (start > 0)
            {
                int before = start - 1;
                if (char.IsLowSurrogate(text[before]) && before > 0 &&
                    char.IsHighSurrogate(text[before - 1])) before--;
                if (IsWordChar(text, before)) return false;
            }
            int end = start + length;
            if (end < text.Length && IsWordChar(text, end)) return false;
            return true;
        }

        private static bool IsWordChar(string text, int index)
        {
            UnicodeCategory category =
                CharUnicodeInfo.GetUnicodeCategory(text, index);
            return category == UnicodeCategory.UppercaseLetter ||
                   category == UnicodeCategory.LowercaseLetter ||
                   category == UnicodeCategory.TitlecaseLetter ||
                   category == UnicodeCategory.ModifierLetter ||
                   category == UnicodeCategory.OtherLetter ||
                   category == UnicodeCategory.DecimalDigitNumber ||
                   category == UnicodeCategory.LetterNumber ||
                   category == UnicodeCategory.OtherNumber ||
                   IsWordChar(text[index]);
        }

        private static bool IsWordChar(char c)
        {
            if (char.IsLetterOrDigit(c) || c == '_') return true;
            // Dari/Arabic words carry combining marks (diacritics) and
            // ZWNJ/ZWJ joiners inside the word ("می‌شود"): treating
            // them as boundaries made whole-word match a word part.
            if (c == '\u200C' || c == '\u200D') return true;
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
            return category == UnicodeCategory.NonSpacingMark
                || category == UnicodeCategory.SpacingCombiningMark
                || category == UnicodeCategory.EnclosingMark;
        }

        /// <summary>SHA-256 hex of a text, the find/replace revert guard:
        /// the current main-story text must hash to the expected after-text
        /// before any occurrence is touched.</summary>
        /// <summary>SHA-256 over text fed in chunks (UTF-16LE code
        /// units, so a chunk boundary inside a surrogate pair still
        /// hashes exactly like the whole). Lets the COM reader hash
        /// a huge revision range in bounded slices instead of
        /// materializing it or keying only its first 400 chars.</summary>
        public static string HashTextChunks(
            IEnumerable<string> chunks)
        {
            using (var sha = SHA256.Create())
            {
                if (chunks != null)
                    foreach (string chunk in chunks)
                    {
                        // Manual UTF-16LE code units: Encoding.Unicode
                        // replaces a lone surrogate half at a chunk
                        // boundary with U+FFFD, changing the hash.
                        string text = chunk ?? "";
                        byte[] bytes = new byte[text.Length * 2];
                        for (int i = 0; i < text.Length; i++)
                        {
                            bytes[i * 2] = (byte)text[i];
                            bytes[i * 2 + 1] = (byte)(text[i] >> 8);
                        }
                        sha.TransformBlock(bytes, 0, bytes.Length,
                            null, 0);
                    }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                var sb = new StringBuilder(sha.Hash.Length * 2);
                foreach (byte b in sha.Hash)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string GuardHash(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
