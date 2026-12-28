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
        public int StoryType = -1; // raw WdStoryType, -1 = unread
        public string FormatDescription; // property revisions: Bold/Italic/...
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
        public const int MaxReplaceChars = 255;     // Word's Replacement limit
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
                // \v manual line break / \f page break are
                // structure too: dropping them glued words in
                // previews ("firstsecond").
                if (c == '\r' || c == '\n' || c == '\v' ||
                    c == '\f') sb.Append('¶');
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
                revision.DateText ?? "",
                // Null story is UNKNOWN, not main: collapsing it
                // onto "main" merged separator-story revisions with
                // main-story ones at the same offsets. Raw story
                // type and format description separate property
                // revisions (bold vs italic, same author/range).
                revision.Story ?? "",
                revision.StoryType.ToString(CultureInfo.InvariantCulture),
                (revision.FormatDescription ?? "").Trim(),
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

        /// <summary>True only when <paramref name="expectedKey"/>
        /// matches this revision. Absent key fails CLOSED: indexes
        /// shift after every decision/edit, so index-only targeting
        /// consumed whatever revision shifted into that index. A
        /// degraded re-read (COM failures left type-? with no
        /// author/date/range) never matches, even its own key —
        /// two unreadable revisions share that empty fingerprint.</summary>
        public static bool MatchesKey(WordRevisionInfo revision, string expectedKey)
        {
            if (revision == null ||
                string.IsNullOrWhiteSpace(expectedKey)) return false;
            if ((revision.Type == null || revision.Type == "type-?") &&
                string.IsNullOrWhiteSpace(revision.Author) &&
                string.IsNullOrWhiteSpace(revision.DateText) &&
                revision.Start == 0 && revision.End == 0)
                return false;
            return string.Equals(
                RevisionKey(revision), expectedKey.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Accept/reject-all guard: the preview pins the
        /// revision count it listed into _expectedCount; a revision
        /// arriving between preview and apply must not be consumed
        /// unseen. Absent pin (apply without preview) also refuses.</summary>
        public static void CheckExpectedCount(
            Newtonsoft.Json.Linq.JObject args, int actualCount)
        {
            var token = args == null ? null : args["_expectedCount"];
            int expected;
            if (token == null ||
                !int.TryParse(token.ToString(),
                    NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out expected))
                throw new ArgumentException(
                    "review accept/reject-all requires the previewed " +
                    "revision count; re-run so the preview lists them.");
            if (expected != actualCount)
                throw new InvalidOperationException(
                    "Revision count changed since preview (" + expected +
                    " -> " + actualCount + "); nothing was decided. " +
                    "Re-read the review list and try again.");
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

        /// <summary>Preview-to-apply identity pin for a header/
        /// footer write: section index + story + before-text +
        /// link/odd-even/first-page flags. Preview resolved the
        /// section from the selection, apply re-resolved the live
        /// selection with no pin, so a click into another section
        /// (or linking it) during confirmation wrote a section
        /// the approver never saw and Reject pointed elsewhere.</summary>
        public static string HeaderFooterPin(int sectionIndex,
            string story, string beforeText, bool linkToPrevious,
            bool oddEvenOn, bool differentFirstPageOn)
        {
            using (var sha = SHA256.Create())
            {
                string material = sectionIndex + "\u0001" +
                    (story ?? "") + "\u0001" + (beforeText ?? "") +
                    "\u0001" + (linkToPrevious ? "1" : "0") +
                    (oddEvenOn ? "1" : "0") +
                    (differentFirstPageOn ? "1" : "0");
                byte[] hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(material));
                return BitConverter.ToString(hash)
                    .Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>Refuse when the live header/footer no longer
        /// matches the previewed pin. No pin (direct apply
        /// without preview) keeps the old behaviour.</summary>
        public static void CheckHeaderFooterPin(
            Newtonsoft.Json.Linq.JObject a, int sectionIndex,
            string story, string beforeText, bool linkToPrevious,
            bool oddEvenOn, bool differentFirstPageOn)
        {
            var token = a == null ? null
                : a["_expectedHeaderFooterPin"];
            if (token == null ||
                token.Type != Newtonsoft.Json.Linq.JTokenType.String)
                return;
            string expected = (string)token;
            if (expected.Length == 0) return;
            string live = HeaderFooterPin(sectionIndex, story,
                beforeText, linkToPrevious, oddEvenOn,
                differentFirstPageOn);
            if (!string.Equals(expected, live,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "The header/footer changed since preview " +
                    "(section, link or text); nothing was written. " +
                    "Re-read the document and try again.");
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
            // ^^ unescaped to the literal ^ Word actually
            // matches/writes: the journal snapshot must store
            // these, never the raw ^^ spelling.
            public string LiteralFind;
            public string LiteralReplace;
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
        /// <summary>Header/footer identity blocker: a
        /// LinkToPrevious story is shared with earlier sections, so
        /// a one-section snapshot cannot prove Reject restores every
        /// affected section; first/even-page writes enable a
        /// PageSetup setting Reject does not restore when it was
        /// off. Returns the reason, or null when text-only revert
        /// is faithful.</summary>
        /// <summary>Why the before-text alone cannot be restored by
        /// writing Range.Text back, or null when it can. Reject
        /// stores only the text: a multi-paragraph header (internal
        /// paragraph/manual-break marks) would come back as one
        /// paragraph in the after-text's formatting, and the
        /// per-paragraph styles/alignments are gone either way.
        /// Preview and journal must not claim reversible then.</summary>
        public static string HeaderFooterTextBlocker(string before)
        {
            string text = before ?? "";
            // Trailing marks are the story's implicit final
            // paragraph mark, already trimmed by callers; any
            // mark left inside is real structure.
            string core = text.TrimEnd('\r', '\a');
            if (core.IndexOf('\r') >= 0 || core.IndexOf('\v') >= 0 ||
                core.IndexOf('\n') >= 0 || core.IndexOf('\a') >= 0)
                return "it spans multiple paragraphs, whose " +
                    "formatting Reject cannot restore";
            return null;
        }
        /// <summary>Uniform header/footer format particles
        /// (db0507d27): style + paragraph format + font of a
        /// verified single-paragraph uniform header/footer,
        /// encoded for the journal snapshot so Reject restores
        /// the rich look (all bold/red/underlined/centred), not
        /// just the text in whatever format apply left behind.
        /// Fixed particle count and a unit-separator join; a
        /// particle carrying the separator (or a wrong count)
        /// refuses instead of encoding an ambiguous snapshot
        /// restore would misparse.</summary>
        public const int HeaderFooterFormatParticleCount = 50;
        // 49-particle entries (pre-db0807d27) never captured
        // LanguageIDBi, the complex-script proofing language;
        // they decode and restore exactly what they captured.
        public const int HeaderFooterFormatLegacyParticleCount
            = 49;

        public static string HeaderFooterFormatEncode(
            string[] particles)
        {
            if (particles == null ||
                (particles.Length !=
                    HeaderFooterFormatParticleCount &&
                 particles.Length !=
                    HeaderFooterFormatLegacyParticleCount))
                return null;
            foreach (string particle in particles)
                if (particle == null ||
                    particle.IndexOf('\u001f') >= 0)
                    return null;
            // Particle validation (db0807d27): encode used to
            // accept any garbage, so a mixed/undefined value
            // (9999999) or a corrupt journal particle threw
            // into COM mid-restore after earlier particles had
            // already mutated the range. Refuse here, so
            // capture stays null / decode fails closed.
            // Indices follow HeaderFooterUniformFormat order;
            // 47 = LanguageID, 48 = NoProofing, 49 =
            // LanguageIDBi (db0807d27).
            var inv = CultureInfo.InvariantCulture;
            Func<int, int, int, bool> intIn = (i, lo, hi) =>
            {
                int v;
                return int.TryParse(particles[i],
                        NumberStyles.Integer, inv, out v) &&
                    v >= lo && v <= hi;
            };
            Func<int, bool> tri = i => intIn(i, -1, 0);
            Func<int, double, double, bool> numIn =
                (i, lo, hi) =>
            {
                double v;
                return double.TryParse(particles[i],
                        NumberStyles.Float, inv, out v) &&
                    !double.IsNaN(v) &&
                    !double.IsInfinity(v) &&
                    v >= lo && v <= hi;
            };
            if (!intIn(1, 0, 8) ||      // alignment
                !intIn(2, 0, 1) ||      // reading order
                !numIn(3, 0, 10000) ||  // space before
                !numIn(4, 0, 10000) ||  // space after
                !intIn(5, 0, 5) ||      // line spacing rule
                !numIn(6, 0, 10000) ||  // line spacing
                !numIn(7, -10000, 10000) ||
                !numIn(8, -10000, 10000) ||
                !numIn(9, -10000, 10000) ||
                !tri(10) || !tri(11) || !tri(12) ||
                !tri(13) ||
                !intIn(14, 1, 10) ||    // outline level
                !tri(15) || !tri(16) ||
                !numIn(22, 0.01, 999) || // size (mixed=9999999)
                !numIn(23, 0.01, 999) || // size Bi
                !tri(24) || !tri(25) || !tri(26) ||
                !tri(27) ||
                !intIn(28, int.MinValue, 16777215) ||
                particles[28] == "9999999" ||
                !intIn(29, 0, 100) ||   // underline style
                !intIn(30, int.MinValue, 16777215) ||
                particles[30] == "9999999" ||
                !intIn(31, 0, 16) ||    // highlight index
                !tri(32) || !tri(33) || !tri(34) ||
                !tri(35) || !tri(36) || !tri(37) ||
                !tri(38) || !tri(39) || !tri(40) ||
                !tri(41) || !tri(42) ||
                !numIn(43, 0, 10000) || // kerning threshold
                !numIn(44, -10000, 10000) || // spacing
                !intIn(45, 1, 1000) ||  // scaling percent
                !intIn(46, -10000, 10000) || // position
                particles[46] == "9999999" ||
                !intIn(47, 0, 99999) || // LanguageID
                !tri(48))               // NoProofing
                return null;
            if (particles.Length ==
                    HeaderFooterFormatParticleCount &&
                !intIn(49, 0, 99999))   // LanguageIDBi
                return null;
            return string.Join("\u001f", particles);
        }

        public static bool TryHeaderFooterFormatDecode(
            string encoded, out string[] particles)
        {
            particles = null;
            if (string.IsNullOrEmpty(encoded)) return false;
            string[] parts = encoded.Split('\u001f');
            if (HeaderFooterFormatEncode(parts) == null)
                return false;
            particles = parts;
            return true;
        }

        /// <summary>Legacy-aware header/footer format match
        /// (db0807d27): a 49-particle entry never captured
        /// LanguageIDBi, so exact equality made the guard
        /// refuse and the read-back fail every legacy restore.
        /// Compare exactly the particles the shorter side
        /// captured; both sides must decode first.</summary>
        public static bool HeaderFooterFormatMatches(
            string live, string expected)
        {
            string[] a, b;
            if (!TryHeaderFooterFormatDecode(live, out a) ||
                !TryHeaderFooterFormatDecode(expected, out b))
                return false;
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
                if (!string.Equals(a[i], b[i],
                        StringComparison.Ordinal))
                    return false;
            return true;
        }

        /// <summary>Word underline-colour none semantics
        /// (db0707d27): wdColorBlack (0) captured while
        /// Underline is wdUnderlineNone (0) is a dormant/none
        /// colour, not an explicit black underline colour;
        /// writing it back paints dormant black where none
        /// was set. wdColorAutomatic (-16777216) is the
        /// explicit none and is written, as are a real dormant
        /// colour and black on an active underline; the
        /// caller's exact re-capture read-back proves the
        /// none state.</summary>
        public static bool UnderlineColorShouldWrite(
            int wdUnderline, int wdColor)
        { return wdUnderline != 0 || wdColor != 0; }

        public static string HeaderFooterIdentityBlocker(
            bool linkToPrevious, string capability,
            bool differentFirstPageOn, bool oddEvenOn)
        {
            if (linkToPrevious)
                return "it is linked to the previous section";
            string id = (capability ?? "").Trim().ToLowerInvariant();
            if (id.EndsWith("first_page", StringComparison.Ordinal) &&
                !differentFirstPageOn)
                return "applying enables Different First Page, " +
                    "which Reject does not restore";
            if (id.EndsWith("even_page", StringComparison.Ordinal) &&
                !oddEvenOn)
                return "applying enables Different Odd/Even " +
                    "headers, which Reject does not restore";
            return null;
        }

        /// <summary>Section identity beyond LinkToPrevious: the
        /// header/footer snapshot addressed its section by 1-based
        /// index only, so inserting/deleting a section before it
        /// (or replacing it) made Reject write the before-text into
        /// a DIFFERENT section whose story happened to hold the
        /// after-text, and the read-back on that same wrong section
        /// passed. Capture therefore also records the section count
        /// and a page-setup fingerprint (start type, page size,
        /// orientation, margins, header/footer distance, first/
        /// even settings); Reject refuses when either differs.
        /// Legacy entries (no count/fingerprint captured) keep the
        /// old index+after-text guard only.</summary>
        public static bool SectionIdentityMatches(
            int capturedCount, string capturedFingerprint,
            int liveCount, string liveFingerprint)
        {
            if (capturedCount < 1 ||
                string.IsNullOrEmpty(capturedFingerprint))
                return true; // legacy entry: nothing captured
            if (liveCount != capturedCount) return false;
            return string.Equals(capturedFingerprint,
                liveFingerprint, StringComparison.Ordinal);
        }

        /// <summary>Find/replace revert preflight: validate every
        /// occurrence position (bounds, exact replacement text,
        /// no duplicates/overlaps except repeated deletions at one
        /// point) BEFORE mutating, and compute the exact expected
        /// reverted text for read-back verification. A tampered
        /// journal previously double-wrote occurrences and the
        /// revert reported success with no read-back at all.</summary>
        public static bool FindReplaceRevertPreflight(
            string current, IList<int> positions, string replace,
            string find, out string expectedReverted)
        {
            expectedReverted = null;
            current = current ?? "";
            replace = replace ?? "";
            find = find ?? "";
            if (positions == null || positions.Count == 0 ||
                find.Length == 0) return false;
            var sorted = new List<int>(positions);
            sorted.Sort();
            for (int i = 0; i < sorted.Count; i++)
            {
                int pos = sorted[i];
                if (pos < 0 || pos + replace.Length > current.Length)
                    return false;
                if (replace.Length > 0 && !string.Equals(
                        current.Substring(pos, replace.Length),
                        replace, StringComparison.Ordinal))
                    return false;
                if (i > 0)
                {
                    int prev = sorted[i - 1];
                    // Empty replacement = deletion: repeated
                    // insertions at the same point are the exact
                    // inverse. Anything else must not overlap.
                    if (replace.Length == 0)
                    { if (pos < prev) return false; }
                    else if (pos < prev + replace.Length) return false;
                }
            }
            var sb = new StringBuilder(current);
            for (int i = sorted.Count - 1; i >= 0; i--)
            {
                sb.Remove(sorted[i], replace.Length);
                sb.Insert(sorted[i], find);
            }
            expectedReverted = sb.ToString();
            return true;
        }

        public static FindReplacePlan SimulateFindReplace(
            string beforeText, string find, string replace,
            bool matchCase, bool wholeWord)
        {
            beforeText = beforeText ?? "";
            find = find ?? "";
            replace = replace ?? "";
            // ^^ is Word's sanctioned literal caret (the safety
            // gate allows exactly that): simulate the literal ^
            // it matches/writes, not the two-character spelling.
            bool findCaretCode, replaceCaretCode;
            string literalFind = UnescapeCarets(find, out findCaretCode);
            string literalReplace = UnescapeCarets(replace,
                out replaceCaretCode);
            var plan = new FindReplacePlan
            {
                AfterText = beforeText,
                AfterPositions = new List<int>(),
                LiteralFind = literalFind,
                LiteralReplace = literalReplace
            };
            string reason = null;
            if (find.Length == 0) reason = "find is empty";
            else if (find.Length > MaxFindChars)
                reason = "find exceeds Word's " + MaxFindChars + "-character limit";
            else if (findCaretCode || replaceCaretCode)
                reason = "Word ^ codes (e.g. ^p, ^&) cannot be snapshotted exactly";
            else if (HasStructuralMark(find) || HasStructuralMark(replace))
                reason = "paragraph/cell/section marks cannot be snapshotted exactly";
            else if (replace.Length > MaxReplaceSnapshotChars)
                reason = "replacement exceeds the journal snapshot cap";
            // Identical find/replace is decided after matching:
            // case-insensitive casing variants (Cat -> cat) do
            // change the text, so "no change" would be false.
            if (findCaretCode || HasStructuralMark(find))
                plan.MatchCountReliable = false;
            find = literalFind;
            replace = literalReplace;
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
            if (reason == null &&
                string.Equals(find, replace, StringComparison.Ordinal))
                reason = "find and replace are identical (no change to revert)";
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

        /// <summary>^^ -> literal ^; any other ^ code (mirroring
        /// OfficeWriteSafety's list) flags hasCode and stays raw.
        /// A trailing lone ^ is literal text.</summary>
        private static string UnescapeCarets(string text, out bool hasCode)
        {
            hasCode = false;
            var sb = new StringBuilder((text ?? "").Length);
            for (int i = 0; i < (text ?? "").Length; i++)
            {
                char c = text[i];
                if (c != '^' || i + 1 >= text.Length)
                {
                    sb.Append(c);
                    continue;
                }
                char next = text[i + 1];
                if (next == '^') { sb.Append('^'); i++; continue; }
                // ^? any character, ^= en dash, ^% section mark:
                // missing here, simulation promised an exact 0
                // while ReplaceAll rewrote every character.
                // ^<digit> is literal math text ("2^3"), not a
                // Word code: the safety gate allows it, so the
                // simulation must count/revert it exactly too.
                if (char.IsLetter(next) ||
                    next == '&' || next == '#' || next == '_' ||
                    next == '$' || next == '+' || next == '~' ||
                    next == '-' || next == '?' || next == '=' ||
                    next == '%')
                    hasCode = true;
                sb.Append(c);
            }
            return sb.ToString();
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
