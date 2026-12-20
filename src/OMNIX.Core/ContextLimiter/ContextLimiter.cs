using System;
using System.Linq;
using System.Text;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Util;

namespace OMNIX.Core.ContextLimiter
{
    /// <summary>Spec Layer 4: rough token estimation (chars/4 heuristic, CJK-aware).</summary>
    public static class TokenEstimator
    {
        public static int EstimateTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int cjk = 0;
            foreach (char c in text)
            {
                if (c >= 0x2E80 && c <= 0x9FFF) cjk++;
            }
            int other = text.Length - cjk;
            return cjk + other / 4;
        }
    }

    /// <summary>Spec Layer 4: splits oversized payloads into manageable chunks.</summary>
    public static class Chunker
    {
        public static string[] SplitByChars(string text, int maxCharsPerChunk)
        {
            if (string.IsNullOrEmpty(text)) return new string[0];
            // A non-positive chunk size (corrupt setting) used to loop
            // forever appending empty chunks until OOM. One chunk preserves
            // the data; callers enforce their own overall caps.
            if (maxCharsPerChunk <= 0 || text.Length <= maxCharsPerChunk)
                return new[] { text };

            var parts = new System.Collections.Generic.List<string>();
            int start = 0;
            while (start < text.Length)
            {
                int len = Math.Min(maxCharsPerChunk, text.Length - start);
                int cut = start + len;
                if (cut < text.Length)
                {
                    // Prefer breaking at a newline so tables/rows stay
                    // intact. Search only inside this chunk: including the
                    // char at `cut` made chunks maxCharsPerChunk+1 long.
                    int nl = text.LastIndexOf('\n', cut - 1, len);
                    if (nl > start) len = nl - start + 1;
                    else if (len > 1 && char.IsHighSurrogate(text[start + len - 1]))
                        len--; // never split a surrogate pair across chunks
                }
                parts.Add(text.Substring(start, len));
                start += len;
            }
            return parts.ToArray();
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
                        if (pieceLength > budget) break;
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

            sb.AppendLine("Host: " + adapter.HostDisplayName);
            sb.AppendLine("Document: " + (ctx.DocumentName ?? "(unnamed)"));
            if (!string.IsNullOrEmpty(ctx.ContainerName)) sb.AppendLine("Container: " + ctx.ContainerName);
            if (ctx.Host == HostType.PowerPoint)
            {
                sb.AppendLine("Slide: " + ctx.CurrentSlideIndex + " / " + ctx.SlideCount);
                if (!string.IsNullOrEmpty(ctx.SlideTitle)) sb.AppendLine("Slide title: " + ctx.SlideTitle);
            }
            if (!string.IsNullOrEmpty(ctx.SelectionAddress))
                sb.AppendLine("Current selection: " + ctx.SelectionAddress);

            // 1) Selection is the most relevant signal — full detail within caps.
            string selection = adapter.ReadSelection();
            if (!string.IsNullOrEmpty(selection))
            {
                int selTokens = TokenEstimator.EstimateTokens(selection);
                if (selTokens > contextMaxTokens / 2)
                    selection = Summarizer.Summarize(selection, contextMaxChars / 2);
                sb.AppendLine();
                sb.AppendLine(UntrustedData.Wrap("CURRENT SELECTION", selection));
            }

            // 2) A compact overview of the whole document (capped much harder).
            if (ctx.Host == HostType.Excel)
            {
                sb.AppendLine();
                sb.AppendLine("Named ranges: " + TextUtil.Truncate(ctx.NamedRanges ?? "(none)", 2000));
                sb.AppendLine("Charts: " + TextUtil.Truncate(ctx.ChartsInfo ?? "(none)", 2000));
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
