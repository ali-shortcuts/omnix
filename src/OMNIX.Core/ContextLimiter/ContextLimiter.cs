using System;
using System.Linq;
using System.Text;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Util;

namespace OMNIX.Core.ContextLimiter
{
    /// <summary>Spec Layer 4: rough token estimation. Latin chars/4,
    /// CJK ~1 token/char, and dense scripts (Arabic/Persian, Hebrew,
    /// Indic, Thai) ~1 token/2 chars: counting Persian at chars/4
    /// underestimated a Dari selection by roughly half, so the
    /// token cap silently admitted about twice the intended payload
    /// for exactly the users this product serves.</summary>
    public static class TokenEstimator
    {
        public static int EstimateTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int cjk = 0, dense = 0;
            foreach (char c in text)
            {
                if (c >= 0x2E80 && c <= 0x9FFF) cjk++;
                else if ((c >= 0x0590 && c <= 0x08FF) ||   // Hebrew/Arabic
                         (c >= 0x0900 && c <= 0x0DFF) ||   // Indic scripts
                         (c >= 0x0E00 && c <= 0x0E7F))     // Thai
                    dense++;
            }
            int other = text.Length - cjk - dense;
            // Round the Latin part up: 1-3 chars are still a token.
            return cjk + dense / 2 + (other + 3) / 4;
        }
    }

    /// <summary>
    /// Spec Layer 4: deterministic local summarizer (no AI call): keeps the structure —
    /// headings/first rows/selection stats — and marks truncation honestly.
    /// </summary>
    public static class Summarizer
    {
        public static string Summarize(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0) return string.Empty;
            if (text.Length <= maxChars) return text;
            // The marker alone is ~70 chars; a smaller cap must still hold.
            if (maxChars < 80)
            {
                int cut = maxChars;
                if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
                return text.Substring(0, cut);
            }
            // Index-scan lines instead of Split('\n'): splitting a huge
            // selection allocated one string per line before any budget
            // was applied. Only candidate lines are materialized, scanning
            // stops once the budget is spent, and the marker is reserved
            // inside maxChars so the result never exceeds the cap.
            const string markerTail = " lines condensed — full data exceeded the context cap]";
            int lineCount = 1;
            for (int i = 0; i < text.Length; i++) if (text[i] == '\n') lineCount++;
            string marker = "…[SUMMARY MODE: " + lineCount + markerTail;
            // A cap in [80, marker.Length) previously returned the
            // marker alone, longer than the cap it was enforcing.
            if (marker.Length > maxChars)
            {
                int cut = maxChars;
                if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
                return text.Substring(0, cut);
            }
            int budget = Math.Max(0, maxChars - marker.Length - Environment.NewLine.Length);
            var keep = new StringBuilder();
            int pos = 0;
            while (pos < text.Length && budget > 0)
            {
                int nl = text.IndexOf('\n', pos);
                int end = nl < 0 ? text.Length : nl;
                int lineEnd = end;
                while (lineEnd > pos && char.IsWhiteSpace(text[lineEnd - 1])) lineEnd--;
                if (lineEnd > pos)
                {
                    bool structural = text[pos] == '#' || text[pos] == '•' ||
                        (lineEnd - pos >= 3 && text[pos] == '-' && text[pos + 1] == '-' && text[pos + 2] == '-');
                    if (structural || keep.Length < maxChars / 3)
                    {
                        int pieceLength = (lineEnd - pos) + Environment.NewLine.Length;
                        if (pieceLength > budget)
                        {
                            // One huge first line (a single-cell /
                            // single-paragraph selection) previously
                            // produced a marker with no content at
                            // all. Keep a surrogate-safe prefix of
                            // it; later oversized lines are skipped
                            // so shorter structural lines still fit.
                            if (keep.Length == 0 && budget >
                                Environment.NewLine.Length)
                            {
                                int take = budget -
                                    Environment.NewLine.Length;
                                if (take > 0 &&
                                    char.IsHighSurrogate(text[pos + take - 1]))
                                    take--;
                                keep.Append(text, pos, take);
                                keep.Append(Environment.NewLine);
                                budget = 0;
                                break;
                            }
                            if (nl < 0) break;
                            pos = nl + 1;
                            continue;
                        }
                        keep.Append(text, pos, lineEnd - pos);
                        keep.Append(Environment.NewLine);
                        budget -= pieceLength;
                    }
                }
                if (nl < 0) break;
                pos = nl + 1;
            }
            keep.Append(marker);
            return keep.ToString();
        }
    }

    /// <summary>
    /// Builds the UNTRUSTED context payload for a request. NEVER lets a whole workbook/document
    /// pass through unfiltered — selection first, document overview second, caps enforced.
    /// </summary>
    public static class ContextLimiter
    {
        // Token estimate that stops once the cap is exceeded instead of
        // scanning an arbitrarily long payload to the end.
        private static int EstimateTokensBounded(string text, int cap)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int limit = Math.Min(text.Length, (cap + 1) * 4);
            return TokenEstimator.EstimateTokens(
                limit == text.Length ? text : text.Substring(0, limit));
        }

        public static string BuildContextPayload(IHostAdapter adapter, OfficeContext ctx)
        {
            if (adapter == null || ctx == null) return string.Empty;
            var settings = SettingsManager.Instance.Settings;
            // Clamp locally as well as in settings sanitization: a corrupt
            // huge cap must not let a whole workbook into the request.
            int contextMaxChars = Math.Max(1000, Math.Min(128 * 1024, settings.ContextMaxChars));
            int contextMaxTokens = Math.Max(250, Math.Min(128 * 1024, settings.ContextMaxTokens));
            var sb = new StringBuilder();

            // Header fields are document-controlled text (file name,
            // sheet name, slide title, Word selection preview): cap
            // each one so a hostile/huge title cannot crowd out the
            // selection or smuggle unbounded bare prompt text past
            // the caps the rest of the payload obeys.
            sb.AppendLine("Host: " + TextUtil.Truncate(adapter.HostDisplayName ?? "", 100));
            sb.AppendLine("Document: " + TextUtil.Truncate(ctx.DocumentName ?? "(unnamed)", 500));
            if (!string.IsNullOrEmpty(ctx.ContainerName)) sb.AppendLine("Container: " + TextUtil.Truncate(ctx.ContainerName, 500));
            if (ctx.Host == HostType.PowerPoint)
            {
                sb.AppendLine("Slide: " + ctx.CurrentSlideIndex + " / " + ctx.SlideCount);
                if (!string.IsNullOrEmpty(ctx.SlideTitle)) sb.AppendLine("Slide title: " + TextUtil.Truncate(ctx.SlideTitle, 500));
            }
            if (!string.IsNullOrEmpty(ctx.SelectionAddress))
                sb.AppendLine("Current selection: " + TextUtil.Truncate(ctx.SelectionAddress, 500));

            // 1) Selection is the most relevant signal — full detail within caps.
            string selection = adapter.ReadSelection();
            if (!string.IsNullOrEmpty(selection))
            {
                // Bounded estimate: scanning a whole-workbook-sized
                // selection char by char just to decide it is over
                // half the token cap is wasted UI-thread work.
                int selTokens = EstimateTokensBounded(selection,
                    contextMaxTokens / 2);
                if (selTokens > contextMaxTokens / 2)
                    selection = Summarizer.Summarize(selection, contextMaxChars / 2);
                sb.AppendLine();
                sb.AppendLine(UntrustedData.Wrap("CURRENT SELECTION", selection));
            }

            // 2) A compact overview of the whole document (capped much harder).
            if (ctx.Host == HostType.Excel)
            {
                sb.AppendLine();
                // Named-range/chart names are document content too:
                // wrap as untrusted like every other document field,
                // never bare prompt text a crafted name can steer.
                sb.AppendLine(UntrustedData.Wrap("NAMED RANGES",
                    TextUtil.Truncate(ctx.NamedRanges ?? "(none)", 2000)));
                sb.AppendLine(UntrustedData.Wrap("CHARTS",
                    TextUtil.Truncate(ctx.ChartsInfo ?? "(none)", 2000)));
                if (!string.IsNullOrEmpty(ctx.ValuesPreview))
                    sb.AppendLine(UntrustedData.Wrap("SELECTION VALUES",
                        TextUtil.Truncate(ctx.ValuesPreview, 4000)));
            }
            else if (ctx.Host == HostType.Word)
            {
                // Headings/notes are document content: wrap as untrusted
                // exactly like the selection, never as bare prompt text.
                sb.AppendLine(UntrustedData.Wrap("DOCUMENT HEADINGS",
                    TextUtil.Truncate(ctx.HeadingsPreview ?? "(none)", 4000)));
                sb.AppendLine("Track Changes: " + TextUtil.YesNo(ctx.HasTrackChanges) +
                              " | Comments: " + ctx.CommentCount);
            }
            else if (ctx.Host == HostType.PowerPoint)
            {
                if (!string.IsNullOrEmpty(ctx.NotesPreview))
                    sb.AppendLine(UntrustedData.Wrap("SPEAKER NOTES",
                        TextUtil.Truncate(ctx.NotesPreview, 400)));
            }

            string whole = sb.ToString();
            int estimated = EstimateTokensBounded(whole, contextMaxTokens);
            if (estimated > contextMaxTokens || whole.Length > contextMaxChars)
            {
                // Summarizing to the char cap alone does not enforce the
                // token cap when the payload is already under it (dense
                // scripts: ~1 token/char). Scale the char target by the
                // observed density, then hard-cap at one char per token.
                int target = contextMaxChars;
                if (estimated > contextMaxTokens && whole.Length > 0)
                    target = Math.Min(target, Math.Max(500,
                        (int)((long)whole.Length * contextMaxTokens / estimated)));
                whole = Summarizer.Summarize(whole, target);
                if (EstimateTokensBounded(whole, contextMaxTokens) > contextMaxTokens)
                    whole = Summarizer.Summarize(whole, contextMaxTokens);
            }
            return whole;
        }
    }
}
