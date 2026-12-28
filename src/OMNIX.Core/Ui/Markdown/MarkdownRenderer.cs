using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Linq;

namespace OMNIX.Core.Ui.Markdown
{
    /// <summary>
    /// Lightweight WPF Markdown renderer tuned for a docked panel, 420 DIP by default and user-resizable (spec Section 5):
    /// headings, bold/italic, inline code, fenced code blocks with simple syntax highlighting,
    /// real tables (not raw text), bullet/numbered lists, links, blockquotes and horizontal rules.
    /// Excel formulas (lines starting with "=" or ```excel blocks) render in monospace.
    /// Zero external dependencies — deterministic behavior inside Office.
    /// </summary>
    public static class MarkdownRenderer
    {
        // Compact chat typography: 13px body in the bubble, ~1.35 line height so
        // many lines fit in the pane. Headings stay bold/larger.
        internal const double BodyLineHeight = 27.0;
        private const double CodeFontSize = 11.5;
        private const double CodeLineHeight = 17.0;
        // Above this, regex Markdown could stall Office; render plain paragraphs.
        private const int MaxMarkdownChars = 120000;
        // The plain fallback itself is bounded too: one Paragraph per
        // line over a multi-megabyte answer (stream cap is far
        // larger) built tens of thousands of WPF blocks and froze
        // layout on final render. Full text stays copyable via the
        // bubble's RawText; the truncation is stated, never silent.
        private const int MaxPlainRenderChars = 240000;
        private const int MaxPlainRenderBlocks = 2000;
        // One fence is ONE block, so the block cap never bounded
        // it: a ~120k-char code block was a single paragraph
        // that froze layout. Bounded with a stated note; full
        // text stays copyable via RawText.
        private const int MaxCodeBlockChars = 60000;
        [ThreadStatic] private static int _quoteDepth;
        // Blocks rendered inside blockquote inner documents:
        // the cap checked only the current doc, so quotes
        // bypassed it (11x2000 inner blocks froze layout).
        [ThreadStatic] private static int _sharedQuoteBlocks;

        [ThreadStatic] private static FlowDocument _renderDocument;
        // Run-length code spans: models emit ``code`` when the
        // code itself contains a backtick. A single-backtick
        // pattern paired one span's closing run with the next
        // span's opening run, rendering the prose between them
        // as code. The closing run must equal the opening run.
        // Backslash-escaped openers (\`, \*, \[) are literal
        // text, never formatting (see ProtectEscapedPunctuation).
        // [\s\S] not .: a code span wrapped over a soft line break
        // (`dotnet\nbuild`) rendered raw backticks and formatting
        // inside the supposed code was applied. Paragraphs are
        // split on blank lines first, so this cannot swallow a
        // following paragraph.
        private static readonly Regex InlineCode = new Regex(@"(?<!\\)(?<!`)(`+)([\s\S]+?)(?<!`)\1(?!`)", RegexOptions.Compiled);
        // Flanking guards: "2 * 3 * 4" is multiplication, not
        // italic " 3 " with the operators eaten. An opener may
        // not be followed by whitespace, a closer may not be
        // preceded by it (CommonMark left/right flanking, lite).
        private static readonly Regex BoldItalic = new Regex(@"(?<!\\)\*\*\*(?!\s)([^*]+?)(?<!\s)\*\*\*", RegexOptions.Compiled);
        private static readonly Regex Bold = new Regex(@"(?<!\\)\*\*(?!\s)([^*]+(?:\*(?!\*)[^*]*)*?)(?<!\s)\*\*", RegexOptions.Compiled);
        // Italic-around-bold ("*a **b** c*") rendered literal
        // asterisks: italic content excluded '*' entirely, while
        // Bold already allows single-'*' content. Mirror it.
        private static readonly Regex Italic = new Regex(@"(?<!\\)(?<!\*)\*(?!\*)(?!\s)((?:[^*]|\*\*[^*]+?\*\*)+?)(?<!\s)\*(?!\*)", RegexOptions.Compiled);
        private static readonly Regex UnderscoreBoldItalic = new Regex(@"(?<!\\)(?<![\w])___(?!\s)((?:[^_]|_(?!_))+?)(?<!\s)___(?![\w])", RegexOptions.Compiled);
        private static readonly Regex UnderscoreBold = new Regex(@"(?<!\\)(?<![\w])__(?!\s)((?:[^_]|_(?!_))+?)(?<!\s)__(?![\w])", RegexOptions.Compiled);
        private static readonly Regex UnderscoreItalic = new Regex(@"(?<!\\)(?<![\w])_(?!_)(?!\s)((?:[^_]|__[^_]+?__)+?)(?<!\s)_(?![\w])", RegexOptions.Compiled);
        // Bare URLs and <https://...> / <www...> / <mail> autolinks were
        // (www. keeps its :port/?query/#fragment suffix: dropping
        // it opened the wrong origin/path).
        // dead text; models emit them constantly. Bounded like
        // Link; trailing sentence punctuation trimmed in code.
        private static readonly Regex Autolink = new Regex(
            @"<(https?://[^\s<>]{1,2048}|www\.[A-Za-z0-9.-]{1,255}\.[A-Za-z]{2,24}(?:[:/?#][^\s<>]{0,2048})?|[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9.-]{1,255}\.[A-Za-z]{2,24})>|(?<![\w@])(https?://(?:\[[0-9A-Fa-f:.]{2,64}\][^\s<>\[\]""]{0,2048}|[^\s<>\[\]""]{1,2048}))|(?<![\w@])(www\.[A-Za-z0-9.-]{1,255}\.[A-Za-z]{2,24}(?:[:/?#][^\s<>\[\]""]{0,2048})?)|(?<![\w@])([A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9.-]{1,255}\.[A-Za-z]{2,24})(?![\w-])",
            RegexOptions.Compiled);
        private static readonly Regex Strike = new Regex(@"(?<!\\)~~(?!\s)([^~]+?)(?<!\s)~~", RegexOptions.Compiled);
        // Bounded + no nested '[': unbounded, "[[[[...a" or "[a](b[a](b"
        // retries the negated classes to end-of-paragraph per '['
        // (quadratic inside the 120k markdown cap, on the UI thread).
        // Over-long link text/URLs render as literal text instead.
        // Balanced parens in the URL (Wikipedia-style) and an
        // optional "title": stopping at the first ')' opened a
        // truncated wrong page plus a stray literal ')'.
        // Title may be "double", 'single' or (paren) quoted;
        // only the double form used to match, so the other two
        // rendered as raw markdown. Label may be empty
        // (![](url) images): AddLink falls back to the URL.
        private static readonly Regex Link = new Regex(@"(?<!\\)!?\[([^\[\]]{0,500})\]\(([^()\s]{1,2048}(?:\([^()\s]{0,512}\)[^()\s]{0,512}){0,4})(?:\s+(?:""[^""\n]{0,200}""|'[^'\n]{0,200}'|\([^()\n]{0,200}\)))?\)", RegexOptions.Compiled);

        /// <summary>
        /// Direction by majority script in the first chunk of text, so a Persian
        /// answer that merely starts with an English term (or vice versa) still
        /// aligns to its real language. Code blocks stay LTR islands regardless.
        /// </summary>
        public static FlowDirection DetectFlowDirection(string text)
        {
            // Pure detector: strong letters only, code/URLs excluded, so a
            // Persian answer opening with English code stays RTL and a
            // digits/punctuation-only text follows the UI language.
            bool fallbackRtl = Localization.Strings.IsPersian(
                Localization.Strings.CurrentLanguage);
            return DetectFlowDirection(text, fallbackRtl);
        }

        public static FlowDirection DetectFlowDirection(string text, bool fallbackRtl)
        {
            return Localization.TextDirection.IsRtl(text, fallbackRtl)
                ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }

        // Each block follows its OWN text: a Persian answer containing an
        // English paragraph (or vice versa) must not render that block
        // half-RTL under the document's majority direction. Blocks with
        // no strong letters inherit the document direction.
        private static FlowDirection BlockDirection(FlowDocument doc, string text)
        {
            return DetectFlowDirection(text,
                doc.FlowDirection == FlowDirection.RightToLeft);
        }

        public static void Render(FlowDocument doc, string markdown)
        {
            if (doc == null) return;
            // Restore the previous document afterwards: leaving this one in
            // the [ThreadStatic] slot would root the last bubble/document
            // (and its text) for the life of the Office UI thread.
            FlowDocument previous = _renderDocument;
            if (_quoteDepth == 0) _sharedQuoteBlocks = 0;
            _renderDocument = doc;
            try { RenderCore(doc, markdown); }
            finally { _renderDocument = previous; }
        }

        private static void RenderCore(FlowDocument doc, string markdown)
        {
            doc.Blocks.Clear();
            if (string.IsNullOrEmpty(markdown)) return;
            if (markdown.Length > MaxMarkdownChars)
            {
                int renderedChars = 0;
                int renderedBlocks = 0;
                bool truncated = false;
                foreach (string chunk in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    if (chunk.Trim().Length == 0) continue;
                    string line = chunk;
                    if (renderedBlocks >= MaxPlainRenderBlocks)
                    {
                        truncated = true;
                        break;
                    }
                    if (renderedChars + line.Length >
                        MaxPlainRenderChars)
                    {
                        // One giant line still shows its bounded
                        // head instead of only the truncation note.
                        int room = MaxPlainRenderChars - renderedChars;
                        if (room <= 0) { truncated = true; break; }
                        if (char.IsHighSurrogate(line[room - 1])) room--;
                        line = line.Substring(0, room);
                        truncated = true;
                    }
                    renderedBlocks++;
                    renderedChars += line.Length;
                    // Same per-block direction/isolation as the normal
                    // path: a long mixed fa/en answer must not render
                    // every block under the document majority.
                    FlowDirection direction = BlockDirection(doc, line);
                    doc.Blocks.Add(new Paragraph(new Run(
                        Localization.BidiText.ForUi(line,
                            direction == FlowDirection.RightToLeft)))
                    {
                        Margin = new Thickness(0, 2, 0, 2),
                        LineHeight = BodyLineHeight,
                        FlowDirection = direction,
                        TextAlignment = direction == FlowDirection.RightToLeft
                            ? TextAlignment.Right : TextAlignment.Left
                    });
                }
                if (truncated)
                {
                    bool rtl = doc.FlowDirection ==
                        FlowDirection.RightToLeft;
                    doc.Blocks.Add(new Paragraph(new Run(
                        Localization.BidiText.ForUi(
                            Localization.Strings.T(
                                "S.Chat.RenderTruncated"),
                            rtl)))
                    {
                        Margin = new Thickness(0, 2, 0, 2),
                        LineHeight = BodyLineHeight,
                        FlowDirection = doc.FlowDirection,
                        TextAlignment = rtl
                            ? TextAlignment.Right : TextAlignment.Left
                    });
                    Logging.Logger.Ui(
                        "markdown plain render truncated chars=" +
                        markdown.Length);
                }
                return;
            }

            string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int i = 0;
            while (i < lines.Length)
            {
                // Same block bound as the plain path: 120k chars of
                // "- a" lines is ~30k WPF blocks and froze layout
                // on the Office UI thread. Full text stays
                // copyable via RawText; truncation is stated.
                if (doc.Blocks.Count + _sharedQuoteBlocks >=
                        MaxPlainRenderBlocks)
                {
                    bool rtlNote = doc.FlowDirection ==
                        FlowDirection.RightToLeft;
                    doc.Blocks.Add(new Paragraph(new Run(
                        Localization.BidiText.ForUi(
                            Localization.Strings.T(
                                "S.Chat.RenderTruncated"),
                            rtlNote)))
                    {
                        Margin = new Thickness(0, 2, 0, 2),
                        LineHeight = BodyLineHeight,
                        FlowDirection = doc.FlowDirection,
                        TextAlignment = rtlNote
                            ? TextAlignment.Right : TextAlignment.Left
                    });
                    Logging.Logger.Ui(
                        "markdown render block-capped chars=" +
                        markdown.Length);
                    break;
                }
                string line = lines[i];

                char fenceChar;
                string fenceLang;
                int fenceLength;
                if (TryFence(line, out fenceChar, out fenceLang,
                        out fenceLength))
                {
                    string lang = fenceLang;
                    var codeLines = new List<string>();
                    i++;
                    while (i < lines.Length &&
                           !IsFenceClose(lines[i], fenceChar, fenceLength))
                    {
                        codeLines.Add(lines[i]);
                        i++;
                    }
                    i++; // closing fence
                    doc.Blocks.Add(BuildCodeBlock(string.Join(Environment.NewLine, codeLines), lang));
                    continue;
                }

                // GFM tables need no leading/trailing pipe:
                // "a | b" over "--- | ---" is a table too.
                var headerCells = line.IndexOf('|') >= 0
                    ? SplitRow(line) : null;
                if (headerCells != null && i + 1 < lines.Length &&
                    IsTableSeparatorRow(lines[i + 1], headerCells.Length))
                {
                    // Markdown table with separator row
                    var header = headerCells;
                    var alignments =
                        ParseTableAlignments(lines[i + 1]);
                    i += 2;
                    var rows = new List<string[]>();
                    // Pipe-less rows are one-cell rows padded by
                    // BuildTable (GFM); demanding a pipe in a
                    // multi-column table ended it at the first
                    // such row and stranded the rest as raw text.
                    while (i < lines.Length &&
                           lines[i].Trim().Length > 0 &&
                           (lines[i].IndexOf('|') >= 0 ||
                            !IsBlockStart(lines[i])))
                    {
                        rows.Add(SplitRow(lines[i]));
                        i++;
                    }
                    doc.Blocks.Add(BuildTable(doc, header, rows,
                        alignments));
                    continue;
                }

                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("#"))
                {
                    int level = 0;
                    while (level < trimmed.Length && trimmed[level] == '#') level++;
                    // "#hashtag" and "####### x" are text, not headings.
                    if (level > 6 || (level < trimmed.Length && trimmed[level] != ' ' && trimmed[level] != '\t'))
                    {
                        // fall through to paragraph handling below
                    }
                    else
                    {
                        var p = new Paragraph();
                        p.FlowDirection = BlockDirection(doc, trimmed.Substring(level));
                        p.FontSize = level <= 1 ? 17.0 : (level == 2 ? 16.0 : 15.0);
                        p.FontWeight = FontWeights.Bold;
                        p.LineHeight = p.FontSize * 1.6;
                        p.Margin = new Thickness(0, 7, 0, 3);
                        AddInlineRuns(p, TrimHeadingClosingHashes(
                            trimmed.Substring(level).Trim()));
                        doc.Blocks.Add(p);
                        i++;
                        continue;
                    }
                }

                if (IsHorizontalRule(trimmed))
                {
                    var hr = new Paragraph(new Run(new string('─', 34)))
                    {
                        Foreground = TryFindBrush("B.Border"),
                        Margin = new Thickness(0, 4, 0, 4)
                    };
                    doc.Blocks.Add(hr);
                    i++;
                    continue;
                }

                string quoteFirst;
                int quoteNest;
                if (TryQuoteLine(trimmed, out quoteFirst, out quoteNest))
                {
                    // Consecutive quote lines are one quote block.
                    // ">text", ">> nested" and blank ">" lines are
                    // quote lines too; only "> " used to count, so
                    // those split the quote into raw paragraphs.
                    var quoteLines = new List<string> { quoteFirst };
                    int nest = quoteNest;
                    i++;
                    while (i < lines.Length)
                    {
                        string content;
                        int lineNest;
                        if (TryQuoteLine(lines[i].TrimStart(),
                                out content, out lineNest))
                        {
                            quoteLines.Add(content);
                            if (lineNest > nest) nest = lineNest;
                            i++;
                        }
                        else if (lines[i].Trim().Length > 0 &&
                                 !IsBlockStart(lines[i]) &&
                                 quoteLines[quoteLines.Count - 1]
                                     .Trim().Length > 0)
                        {
                            // Lazy continuation: a wrapped quote
                            // line without ">" still belongs to it.
                            quoteLines.Add(lines[i].Trim());
                            i++;
                        }
                        else break;
                    }
                    string quote = string.Join("\n", quoteLines);
                    bool rtl = BlockDirection(doc, quote) == FlowDirection.RightToLeft;
                    // Nest count is unbounded (">>>>>>>>… x"): indent
                    // past the pane width clipped the quote text
                    // entirely. Cap like bullet/numbered indent.
                    double nestIndent = 10 + (Math.Min(nest, 4) - 1) * 10;
                    // Inner blocks (heading/list/fence/table) render
                    // as blocks, not literal markdown in one
                    // paragraph. Depth-capped: ">>>>..." nesting
                    // recurses once per level.
                    var section = new Section
                    {
                        Margin = rtl ? new Thickness(0, 2, nestIndent, 2)
                                     : new Thickness(nestIndent, 2, 0, 2),
                        Padding = rtl ? new Thickness(0, 2, 6, 2)
                                      : new Thickness(6, 2, 0, 2),
                        BorderBrush = TryFindBrush("B.Accent"),
                        BorderThickness = rtl ? new Thickness(0, 0, 2, 0)
                                              : new Thickness(2, 0, 0, 0),
                        FlowDirection = rtl ? FlowDirection.RightToLeft
                                            : FlowDirection.LeftToRight
                    };
                    if (_quoteDepth < 4)
                    {
                        var inner = new FlowDocument
                        {
                            FlowDirection = section.FlowDirection
                        };
                        // Theme brushes live on the outer doc's
                        // Resources; without copying them every
                        // TryFindBrush inside a quote fell back
                        // to black (invisible on the black chat
                        // background in Dark theme).
                        foreach (System.Collections.DictionaryEntry entry
                                 in doc.Resources)
                            inner.Resources[entry.Key] = entry.Value;
                        _quoteDepth++;
                        try { Render(inner, quote); }
                        finally { _quoteDepth--; }
                        _sharedQuoteBlocks += inner.Blocks.Count;
                        var blocks = new List<Block>(inner.Blocks);
                        foreach (Block block in blocks)
                        {
                            inner.Blocks.Remove(block);
                            section.Blocks.Add(block);
                        }
                    }
                    if (section.Blocks.Count == 0)
                    {
                        var p = new Paragraph
                        {
                            LineHeight = BodyLineHeight,
                            FlowDirection = section.FlowDirection
                        };
                        AddInlineRuns(p,
                            string.Join(" ", quoteLines));
                        section.Blocks.Add(p);
                    }
                    doc.Blocks.Add(section);
                    continue;
                }

                // Bullet list, with nesting from leading indent
                // (2 spaces or one tab per level; "+ " is a bullet
                // too, and a tab after the marker counts).
                int bulletIndent;
                string bulletItem;
                if (TryBulletItem(line, out bulletIndent, out bulletItem))
                {
                    int indent = bulletIndent;
                    string item = bulletItem;
                    bool rtl = BlockDirection(doc, item) == FlowDirection.RightToLeft;
                    var p = new Paragraph
                    {
                        Margin = rtl ? new Thickness(0, 1, 12 + indent * 14, 1)
                                     : new Thickness(12 + indent * 14, 1, 0, 1),
                        LineHeight = BodyLineHeight,
                        FlowDirection = rtl ? FlowDirection.RightToLeft
                                            : FlowDirection.LeftToRight
                    };
                    string marker = "•  ";
                    string taskMarker, taskRest;
                    if (TryTaskMarker(item, out taskMarker,
                            out taskRest))
                    {
                        marker = taskMarker;
                        item = taskRest;
                    }
                    p.Inlines.Add(new Run(marker) { Foreground = TryFindBrush("B.Accent") });
                    AddInlineRuns(p, item);
                    doc.Blocks.Add(p);
                    i++;
                    continue;
                }

                var numbered = NumberedItem.Match(trimmed);
                if (numbered.Success)
                {
                    int indent = Math.Min(3, LeadingWidth(line) / 2);
                    string item = trimmed.Substring(numbered.Length);
                    bool rtl = BlockDirection(doc, item) == FlowDirection.RightToLeft;
                    var p = new Paragraph
                    {
                        Margin = rtl ? new Thickness(0, 1, 12 + indent * 14, 1)
                                     : new Thickness(12 + indent * 14, 1, 0, 1),
                        LineHeight = BodyLineHeight,
                        FlowDirection = rtl ? FlowDirection.RightToLeft
                                            : FlowDirection.LeftToRight
                    };
                    string numberMarker = numbered.Value.Trim() + "  ";
                    string numTaskMarker, numTaskRest;
                    if (TryTaskMarker(item, out numTaskMarker,
                            out numTaskRest))
                    {
                        numberMarker += numTaskMarker;
                        item = numTaskRest;
                    }
                    p.Inlines.Add(new Run(numberMarker) { Foreground = TryFindBrush("B.Accent") });
                    AddInlineRuns(p, item);
                    doc.Blocks.Add(p);
                    i++;
                    continue;
                }

                if (trimmed.Length == 0)
                {
                    i++;
                    continue;
                }

                // Excel formula line (monospace styling)
                if (trimmed.StartsWith("=") || trimmed.StartsWith("+SUM") || trimmed.StartsWith("=SUM"))
                {
                    doc.Blocks.Add(BuildCodeBlock(trimmed, "excel"));
                    i++;
                    continue;
                }

                // Paragraph (merge consecutive lines). A setext
                // underline ("Title" over "===" / "---") makes
                // the whole paragraph a heading; it used to show
                // the underline as text, or title + rule.
                // Raw lines kept: hard-break markers (trailing
                // backslash / two spaces) live in the trailing
                // whitespace Trim() used to erase.
                var paraLines = new List<string> { line };
                int setextLevel = 0;
                i++;
                while (i < lines.Length)
                {
                    string nx = lines[i];
                    if (IsSetextUnderline(lines[i], out setextLevel))
                    {
                        i++;
                        break;
                    }
                    if (nx.TrimStart().Length == 0 ||
                        IsBlockStart(lines, i)) break;
                    paraLines.Add(nx);
                    i++;
                }
                string paraText = JoinParagraphLines(paraLines);
                var bodyPara = new Paragraph
                {
                    Margin = setextLevel > 0
                        ? new Thickness(0, 7, 0, 3)
                        : new Thickness(0, 2, 0, 2),
                    LineHeight = setextLevel > 0
                        ? (setextLevel == 1 ? 17.0 : 16.0) * 1.6
                        : BodyLineHeight,
                    FlowDirection = BlockDirection(doc, paraText)
                };
                if (setextLevel > 0)
                {
                    bodyPara.FontSize = setextLevel == 1 ? 17.0 : 16.0;
                    bodyPara.FontWeight = FontWeights.Bold;
                }
                AddInlineRuns(bodyPara, paraText);
                doc.Blocks.Add(bodyPara);
            }
        }

        // Models emit ~~~ fences and indent fences inside lists;
        // only a column-0 ``` used to open a code block, so the
        // code rendered as prose with the fences showing.
        private static bool TryFence(string line, out char fenceChar,
            out string lang, out int runLength)
        {
            fenceChar = '\0';
            lang = string.Empty;
            runLength = 0;
            int indent = 0;
            while (indent < line.Length && line[indent] == ' ')
                indent++;
            if (indent > 3 || line.Length - indent < 3) return false;
            char c = line[indent];
            if (c != '`' && c != '~') return false;
            // Run length matters: a ```` fence wraps ``` examples
            // (models showing markdown), and only a run at least
            // as long closes it.
            int run = 0;
            while (indent + run < line.Length &&
                   line[indent + run] == c) run++;
            if (run < 3) return false;
            // A backtick fence's info string may not contain
            // backticks (that is inline code in a paragraph).
            string info = line.Substring(indent + run).Trim();
            if (c == '`' && info.IndexOf('`') >= 0) return false;
            fenceChar = c;
            // Language is the first info token: "python title=x",
            // "{.python}" and "language-python" all missed the
            // highlighter switch and rendered unhighlighted.
            lang = info.Length == 0 ? string.Empty
                : info.Split(new[] { ' ', '\t' },
                    StringSplitOptions.RemoveEmptyEntries)[0]
                    .Trim('{', '}', '.');
            if (lang.StartsWith("language-",
                    StringComparison.OrdinalIgnoreCase))
                lang = lang.Substring("language-".Length);
            runLength = run;
            return true;
        }

        private static bool IsFenceClose(string line, char fenceChar,
            int openingLength)
        {
            char c;
            string lang;
            int run;
            // Closing fence: same char, run at least the opening
            // length, and no info string.
            return TryFence(line, out c, out lang, out run) &&
                   c == fenceChar && run >= openingLength &&
                   lang.Length == 0;
        }

        private static bool IsHorizontalRule(string trimmed)
        {
            // Only a line of 3+ identical rule characters: "***bold***"
            // or "--- text" is content, not a horizontal rule.
            string t = trimmed.Trim();
            if (t.Length < 3) return false;
            char c = t[0];
            if (c != '-' && c != '*' && c != '_') return false;
            int ruleChars = 0;
            foreach (char ch in t)
            {
                if (ch == c) ruleChars++;
                // Tabs separate rule chars too ("-\t-\t-").
                else if (ch != ' ' && ch != '\t') return false;
            }
            return ruleChars >= 3;
        }

        private static bool IsBlockStart(string[] lines, int index)
        {
            string line = lines[index];
            string t = line.TrimStart();
            char fc; string fl; int fr;
            string qc; int qn;
            int bi; string bt;
            // Only a real heading breaks a paragraph: "#hashtag
            // more" is prose, and a pipe-start line is a table
            // only with the separator lookahead below — both
            // used to split merged paragraphs in two.
            int hashLevel = 0;
            while (hashLevel < t.Length && t[hashLevel] == '#')
                hashLevel++;
            bool heading = hashLevel >= 1 && hashLevel <= 6 &&
                (hashLevel == t.Length || t[hashLevel] == ' ' ||
                 t[hashLevel] == '\t');
            if (heading ||
                TryFence(line, out fc, out fl, out fr) ||
                TryQuoteLine(t, out qc, out qn) ||
                TryBulletItem(line, out bi, out bt) ||
                IsHorizontalRule(t) ||
                NumberedItem.IsMatch(t))
                return true;
            // A formula line after prose (no blank line) is the
            // monospace formula block, not paragraph text.
            if (t.StartsWith("=") || t.StartsWith("+SUM"))
                return true;
            // A table header directly after a paragraph line:
            // without the separator lookahead the whole table
            // merged into the paragraph as raw pipes and dashes.
            if (line.IndexOf('|') >= 0 && index + 1 < lines.Length)
            {
                string[] headerCells = SplitRow(line);
                if (IsTableSeparatorRow(lines[index + 1],
                        headerCells.Length))
                    return true;
            }
            return false;
        }

        private static bool IsBlockStart(string line)
        {
            return IsBlockStart(new[] { line }, 0);
        }

        // Paragraph lines join with a space, except after a
        // hard break: a trailing backslash or two trailing
        // spaces is an explicit line break in markdown. It
        // used to show a literal "\" and join lines the model
        // deliberately split (addresses, verse, signatures).
        // The break rides as '\n'; AddPlainRun turns it into a
        // LineBreak inline.
        private static string JoinParagraphLines(
            List<string> rawLines)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < rawLines.Count; k++)
            {
                string raw = rawLines[k];
                string text = raw.Trim();
                bool hardBreak = k + 1 < rawLines.Count &&
                    IsHardBreak(raw);
                if (hardBreak && text.EndsWith("\\") &&
                    !text.EndsWith("\\\\"))
                    text = text.Substring(0, text.Length - 1)
                        .TrimEnd();
                sb.Append(text);
                if (k + 1 < rawLines.Count)
                    sb.Append(hardBreak ? "\n" : " ");
            }
            return sb.ToString();
        }

        private static bool IsHardBreak(string rawLine)
        {
            if (rawLine.EndsWith("  ")) return true;
            string t = rawLine.TrimEnd();
            return t.EndsWith("\\") && !t.EndsWith("\\\\");
        }

        // Setext underline: up to 3 spaces, then only '=' (H1)
        // or only '-' (H2). A table separator has pipes and is
        // handled before paragraph merging ever sees it.
        private static bool IsSetextUnderline(string line, out int level)
        {
            level = 0;
            string t = line.Trim();
            if (t.Length == 0 || LeadingWidth(line) > 3) return false;
            char c = t[0];
            if (c != '=' && c != '-') return false;
            foreach (char ch in t)
                if (ch != c) return false;
            level = c == '=' ? 1 : 2;
            return true;
        }

        // ">text", ">> nested", blank ">" and "> text" are all
        // quote lines; content strips every level, nest counts
        // them for indent.
        private static bool TryQuoteLine(string trimmed,
            out string content, out int nest)
        {
            content = string.Empty;
            nest = 0;
            if (trimmed.StartsWith(">=")) return false;
            string rest = trimmed;
            while (rest.StartsWith(">"))
            {
                nest++;
                rest = rest.Substring(1);
                if (rest.StartsWith(" ") || rest.StartsWith("\t"))
                    rest = rest.Substring(1);
            }
            if (nest == 0) return false;
            content = rest;
            return true;
        }

        private static int LeadingWidth(string line)
        {
            int width = 0;
            foreach (char c in line)
            {
                if (c == ' ') width++;
                else if (c == '\t') width += 4 - (width % 4);
                else break;
            }
            return width;
        }

        // "- ", "* ", "+ ", "• " with space/tab after the marker;
        // indent from spaces AND tabs (a tab-indented item used
        // to render at level 0).
        private static bool TryBulletItem(string line,
            out int indent, out string item)
        {
            indent = 0;
            item = string.Empty;
            string t = line.TrimStart();
            if (t.Length < 2) return false;
            char marker = t[0];
            if (marker != '-' && marker != '*' && marker != '+' &&
                marker != '•' && marker != '–' && marker != '▪' &&
                marker != '▸' && marker != '◦') return false;
            if (t[1] != ' ' && t[1] != '\t') return false;
            // "***bold***" / "---" are not bullets (no space
            // after marker, already excluded); "- - -" is a rule.
            if (IsHorizontalRule(t)) return false;
            indent = Math.Min(3, LeadingWidth(line) / 2);
            item = t.Substring(1).TrimStart();
            return true;
        }

        // "[ ] task" / "[x] task" / bare "[ ]" (empty task):
        // the bare form showed a bullet plus raw "[ ]", and
        // numbered tasks got no checkbox at all. Shared by
        // bullet and numbered items.
        private static bool TryTaskMarker(string item,
            out string marker, out string rest)
        {
            marker = null;
            rest = item;
            if (item.Length < 3 || item[0] != '[' ||
                item[2] != ']' ||
                (item.Length > 3 && item[3] != ' ' &&
                 item[3] != '\t' && item[3] != '\u00A0'))
                return false;
            if (item[1] == ' ') marker = "☐  ";
            else if (item[1] == 'x' || item[1] == 'X')
                marker = "☑  ";
            else return false;
            rest = item.Length > 3
                ? item.Substring(4).TrimStart() : string.Empty;
            return true;
        }

        // "## Title ##" closing hashes are syntax, not text.
        private static string TrimHeadingClosingHashes(string text)
        {
            int end = text.Length;
            while (end > 0 && text[end - 1] == '#') end--;
            if (end == text.Length) return text;
            if (end == 0) return string.Empty;
            if (text[end - 1] != ' ' && text[end - 1] != '\t')
                return text;
            return text.Substring(0, end).TrimEnd();
        }

        // "1. ", "12) ", "۱. ", "۱۲) ", "١. " — Latin, Persian
        // and Arabic-Indic
        // digits, up to 9 (CommonMark): "1000. item" was prose.
        private static readonly Regex NumberedItem = new Regex(
            @"^([0-9]{1,9}|[\u06F0-\u06F9]{1,9}|[\u0660-\u0669]{1,9})[.)]\s+",
            RegexOptions.Compiled);

        // Separator cells are dashes/colons only, one per header
        // column: any pipe line containing "--" used to qualify,
        // silently eating a data row such as | a--b | x |.
        private static bool IsTableSeparatorRow(string row, int columns)
        {
            if (row.IndexOf('|') < 0 && columns > 1) return false;
            string[] cells = SplitRow(row);
            if (cells.Length != columns) return false;
            foreach (string cell in cells)
            {
                string c = cell.Trim();
                if (c.StartsWith(":")) c = c.Substring(1);
                if (c.EndsWith(":")) c = c.Substring(0, c.Length - 1);
                if (c.Length == 0) return false;
                foreach (char ch in c)
                    if (ch != '-') return false;
            }
            return true;
        }

        private static string[] SplitRow(string row)
        {
            string t = row.Trim();
            if (t.StartsWith("|")) t = t.Substring(1);
            // A trailing \| is cell content, not the row border.
            if (t.EndsWith("|") && !t.EndsWith("\\|"))
                t = t.Substring(0, t.Length - 1);
            // Escaped pipes are cell content ("a \| b"), not
            // separators: splitting on them shifted every later
            // cell and dropped the row tail silently.
            t = t.Replace("\\|", "\uE000").Replace("\\`", "\uE001");
            // A pipe inside an inline code cell (`a|b`) is
            // content too: splitting there shifted every later
            // cell exactly like the escaped-pipe case. Code
            // spans are run-length aware: toggling per backtick
            // split a double-backtick cell (``a|b``) at its pipe
            // and an unmatched backtick merged every later cell
            // into one. An opener with no equal closing run is
            // literal text, so pipes after it still split.
            var cells = new List<string>();
            var cell = new StringBuilder();
            int idx = 0;
            while (idx < t.Length)
            {
                char ch = t[idx];
                if (ch == '`')
                {
                    int run = 0;
                    while (idx + run < t.Length &&
                           t[idx + run] == '`') run++;
                    int close = FindCodeSpanClose(t, idx + run, run);
                    int spanEnd = close >= 0 ? close + run : idx + run;
                    cell.Append(t, idx, spanEnd - idx);
                    idx = spanEnd;
                    continue;
                }
                if (ch == '|')
                {
                    cells.Add(cell.ToString());
                    cell.Length = 0;
                    idx++;
                    continue;
                }
                cell.Append(ch);
                idx++;
            }
            cells.Add(cell.ToString());
            string[] result = cells.ToArray();
            for (int k = 0; k < result.Length; k++)
                result[k] = result[k].Replace("\uE000", "|")
                                     .Replace("\uE001", "\\`");
            return result;
        }

        // Index of the next backtick run of exactly runLength
        // at/after start, or -1 (CommonMark code-span closing).
        private static int FindCodeSpanClose(string t, int start,
            int runLength)
        {
            int idx = start;
            while (idx < t.Length)
            {
                if (t[idx] != '`') { idx++; continue; }
                int run = 0;
                while (idx + run < t.Length &&
                       t[idx + run] == '`') run++;
                if (run == runLength) return idx;
                idx += run;
            }
            return -1;
        }

        // Separator alignment (:--- left, ---: right, :---:
        // center) was validated then thrown away, so numeric
        // columns models right-aligned rendered ragged.
        // Null = no explicit alignment (follow cell language).
        private static TextAlignment?[] ParseTableAlignments(
            string separatorRow)
        {
            string[] cells = SplitRow(separatorRow);
            var result = new TextAlignment?[cells.Length];
            for (int k = 0; k < cells.Length; k++)
            {
                string c = cells[k].Trim();
                bool left = c.StartsWith(":");
                bool right = c.EndsWith(":");
                result[k] = left && right ? TextAlignment.Center
                    : right ? TextAlignment.Right
                    : left ? TextAlignment.Left
                    : (TextAlignment?)null;
            }
            return result;
        }

        private static Table BuildTable(FlowDocument doc, string[] header, List<string[]> rows,
            TextAlignment?[] alignments)
        {
            var table = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 4, 0, 6),
                // Column order follows the table's own language.
                FlowDirection = BlockDirection(doc, string.Join(" ", header))
            };
            // Cap columns like rows: one hostile/model line with thousands
            // of pipes must not build thousands of table columns in Office.
            // Width follows the widest row too: cells past the
            // header width were silently dropped.
            int widest = header.Length;
            foreach (var r in rows)
                if (r.Length > widest) widest = r.Length;
            int cols = Math.Min(widest, 32);
            AddColumns(table, cols);

            var headerRow = new TableRow { Background = TryFindBrush("B.Surface") };
            int headerCol = 0;
            foreach (string h in header.Take(cols))
            {
                var hp = new Paragraph { Margin = new Thickness(0), LineHeight = 18, FontWeight = FontWeights.Bold, FontSize = 11.5,
                    FlowDirection = BlockDirection(doc, h) };
                AddInlineRuns(hp, h.Trim());
                if (alignments != null &&
                    headerCol < alignments.Length &&
                    alignments[headerCol].HasValue)
                    hp.TextAlignment = alignments[headerCol].Value;
                headerCol++;
                var cell = new TableCell(hp) { Padding = new Thickness(4, 3, 4, 3) };
                headerRow.Cells.Add(cell);
            }
            // A data row wider than the header widened the
            // table; the header row must pad to the same column
            // count or WPF lays the extra columns headerless
            // and misaligned against the body.
            for (int c = header.Length; c < cols; c++)
            {
                var empty = new TableCell(new Paragraph
                {
                    Margin = new Thickness(0),
                    LineHeight = 18,
                    FontSize = 11.5
                })
                { Padding = new Thickness(4, 3, 4, 3) };
                headerRow.Cells.Add(empty);
            }
            var rg = new TableRowGroup();
            rg.Rows.Add(headerRow);
            table.RowGroups.Add(rg);

            var bodyGroup = new TableRowGroup();
            foreach (var row in rows.Take(40))
            {
                var tr = new TableRow();
                for (int c = 0; c < cols; c++)
                {
                    string val = c < row.Length ? row[c].Trim() : "";
                    var cp = new Paragraph { Margin = new Thickness(0), LineHeight = 18, FontSize = 11.5,
                        FlowDirection = BlockDirection(doc, val) };
                    AddInlineRuns(cp, val);
                    if (alignments != null &&
                        c < alignments.Length &&
                        alignments[c].HasValue)
                        cp.TextAlignment = alignments[c].Value;
                    var cell = new TableCell(cp)
                    {
                        Padding = new Thickness(4, 3, 4, 3),
                        BorderBrush = TryFindBrush("B.Border"),
                        BorderThickness = new Thickness(0, 0, 0, 0.5)
                    };
                    tr.Cells.Add(cell);
                }
                bodyGroup.Rows.Add(tr);
            }
            if (widest > cols)
            {
                // Columns past the cap were silently dropped
                // (rows past 40 already got a note).
                var colNoteRow = new TableRow();
                var colNoteCell = new TableCell(new Paragraph(new Run(
                    string.Format(Localization.Strings.T("S.Review.More"),
                        Localization.BidiText.FormatCount(
                            widest - cols,
                            Localization.Strings.IsPersian(
                                Localization.Strings.CurrentLanguage))))
                    { FontStyle = FontStyles.Italic, FontSize = 11 }))
                { Padding = new Thickness(4), ColumnSpan = cols };
                colNoteRow.Cells.Add(colNoteCell);
                bodyGroup.Rows.Add(colNoteRow);
            }
            if (rows.Count > 40)
            {
                var noteRow = new TableRow();
                var noteCell = new TableCell(new Paragraph(new Run(
                    string.Format(Localization.Strings.T("S.Chat.MoreRows"),
                        Localization.BidiText.FormatCount(rows.Count - 40,
                            Localization.Strings.IsPersian(
                                Localization.Strings.CurrentLanguage))))
                    { FontStyle = FontStyles.Italic, FontSize = 11 }))
                { Padding = new Thickness(4), ColumnSpan = cols };
                noteRow.Cells.Add(noteCell);
                bodyGroup.Rows.Add(noteRow);
            }
            table.RowGroups.Add(bodyGroup);
            return table;
        }

        private static TableColumn[] EnumerableRange(int n)
        {
            var list = new TableColumn[n];
            for (int i = 0; i < n; i++) list[i] = new TableColumn();
            return list;
        }

        private static void AddColumns(Table table, int count)
        {
            foreach (var col in EnumerableRange(count))
                table.Columns.Add(col);
        }

        private static Block BuildCodeBlock(string code, string lang)
        {
            // Trojan-Source hole: fenced/formula code rendered
            // raw, so a U+202E visually reversed code the user
            // then copies. Inline code already stripped these;
            // the fence path must too (ZWNJ/ZWJ survive).
            code = Localization.BidiText
                .StripSpoofingControls(code ?? string.Empty);
            if (code.Length > MaxCodeBlockChars)
            {
                int room = MaxCodeBlockChars;
                if (char.IsHighSurrogate(code[room - 1])) room--;
                code = code.Substring(0, room) + Environment.NewLine +
                    Localization.Strings.T("S.Chat.RenderTruncated");
                Logging.Logger.Ui("markdown code block truncated");
            }
            // Code/formulas are always an LTR island, even inside a Persian (RTL) answer.
            var table = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 4, 0, 6),
                FlowDirection = FlowDirection.LeftToRight
            };
            AddColumns(table, 1);
            var row = new TableRow();
            var cell = new TableCell { Padding = new Thickness(6, 5, 6, 5), Background = TryFindBrush("B.CodeBackground") };

            bool isExcel = string.Equals(lang, "excel", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(lang, "formula", StringComparison.OrdinalIgnoreCase);
            var para = new Paragraph
            {
                Margin = new Thickness(0),
                FontSize = CodeFontSize,
                LineHeight = CodeLineHeight,
                FlowDirection = FlowDirection.LeftToRight,
                TextAlignment = TextAlignment.Left
            };

            if (string.IsNullOrEmpty(lang))
            {
                para.Inlines.Add(new Run(code)
                {
                    FontFamily = new FontFamily("Consolas, Courier New"),
                    FontSize = CodeFontSize,
                    FlowDirection = FlowDirection.LeftToRight
                });
            }
            else
            {
                CodeHighlighter.Highlight(para, code, lang, isExcel);
            }
            cell.Blocks.Add(para);
            row.Cells.Add(cell);
            var group = new TableRowGroup();
            group.Rows.Add(row);
            table.RowGroups.Add(group);
            return table;
        }

        internal static void AddInlineRuns(Paragraph p, string text)
        {
            // Bidi isolation: English terms (Fermentation/grep/belge)
            // inside Persian lines stay intact, never glued/cut.
            text = Localization.BidiText.ForUi(text ?? "",
                p.FlowDirection == FlowDirection.RightToLeft);
            p.TextAlignment = p.FlowDirection == FlowDirection.RightToLeft
                ? TextAlignment.Right : TextAlignment.Left;
            p.FontFamily = new FontFamily("Arial, Tahoma");
            AddInlineCore(p.Inlines, text, 0);
        }

        // Recursive so nested formatting renders instead of
        // showing literal syntax: **[docs](url)** was a bold run
        // of raw markdown (link dropped as nested), **run `x`
        // now** showed backticks. Depth-capped: pathological
        // nesting shrinks 4 chars per level, thousands deep.
        private static void AddInlineCore(
            System.Windows.Documents.InlineCollection inlines,
            string text, int depth, bool suppressLinks = false)
        {
            // Escaped punctuation (\*not italic\*) is literal:
            // protect it before any pattern can claim it, restore
            // in the runs. Depth 0 only; recursion inherits the
            // placeholders.
            if (depth == 0) text = ProtectEscapedPunctuation(text);
            int pos = 0;
            var matches = new List<MatchToken>();

            CollectMatches(matches, InlineCode.Matches(text), InlineMatchType.Code);
            // Inside a hyperlink label, link/autolink tokens
            // built a nested Hyperlink with a DIFFERENT target
            // than the disclosed outer one; click routing then
            // depended on the hit element.
            if (!suppressLinks)
            {
                CollectMatches(matches, Link.Matches(text), InlineMatchType.Link);
                CollectAutolinks(matches, text);
            }
            CollectMatches(matches, BoldItalic.Matches(text), InlineMatchType.BoldItalic);
            CollectMatches(matches, Bold.Matches(text), InlineMatchType.Bold);
            CollectMatches(matches, Strike.Matches(text), InlineMatchType.Strike);
            CollectMatches(matches, Italic.Matches(text), InlineMatchType.Italic);
            CollectMatches(matches, UnderscoreBoldItalic.Matches(text), InlineMatchType.BoldItalic);
            CollectMatches(matches, UnderscoreBold.Matches(text), InlineMatchType.Bold);
            CollectMatches(matches, UnderscoreItalic.Matches(text), InlineMatchType.Italic);
            // Earliest first; at the same start the longest (***x*** over **x**) wins.
            matches.Sort((a, b) => a.Index != b.Index
                ? a.Index.CompareTo(b.Index)
                : b.Length.CompareTo(a.Length));

            // resolve overlaps (keep earliest, drop nested)
            var accepted = new List<MatchToken>();
            int lastEnd = -1;
            foreach (var m in matches)
            {
                if (m.Index >= lastEnd)
                {
                    accepted.Add(m);
                    lastEnd = m.Index + m.Length;
                }
            }

            foreach (var m in accepted)
            {
                if (m.Index > pos)
                    AddPlainRun(inlines,
                        text.Substring(pos, m.Index - pos));

                string inner = text.Substring(m.Index, m.Length);
                switch (m.Type)
                {
                    case InlineMatchType.Code:
                        // Strip the actual backtick run (``code``
                        // strips two), plus one padding space
                        // each side per CommonMark when present.
                        int codeRun = 0;
                        while (codeRun < inner.Length &&
                               inner[codeRun] == '`') codeRun++;
                        string codeText = Strip(inner, codeRun);
                        if (codeText.Length > 2 &&
                            codeText[0] == ' ' &&
                            codeText[codeText.Length - 1] == ' ' &&
                            codeText.Trim().Length > 0)
                            codeText = codeText.Substring(1,
                                codeText.Length - 2);
                        inlines.Add(new Run(
                            RestoreEscapedPunctuation(
                                Localization.BidiText
                                    .StripSpoofingControls(codeText)))
                        {
                            FontFamily = new FontFamily("Consolas, Courier New"),
                            FontSize = CodeFontSize,
                            FlowDirection = FlowDirection.LeftToRight,
                            Background = TryFindBrush("B.CodeBackground"),
                            Foreground = TryFindBrush("B.CodeKeyword")
                        });
                        break;
                    case InlineMatchType.BoldItalic:
                    case InlineMatchType.Bold:
                    case InlineMatchType.Strike:
                    case InlineMatchType.Italic:
                        int strip = m.Type == InlineMatchType.BoldItalic
                            ? 3 : m.Type == InlineMatchType.Italic ? 1 : 2;
                        var span = new System.Windows.Documents.Span();
                        if (m.Type == InlineMatchType.Bold ||
                            m.Type == InlineMatchType.BoldItalic)
                            span.FontWeight = FontWeights.Bold;
                        if (m.Type == InlineMatchType.Italic ||
                            m.Type == InlineMatchType.BoldItalic)
                            span.FontStyle = FontStyles.Italic;
                        if (m.Type == InlineMatchType.Strike)
                            span.TextDecorations =
                                TextDecorations.Strikethrough;
                        string spanInner = Strip(inner, strip);
                        if (depth < 8)
                            AddInlineCore(span.Inlines, spanInner,
                                depth + 1, suppressLinks);
                        else
                            AddPlainRun(span.Inlines, spanInner);
                        inlines.Add(span);
                        break;
                    case InlineMatchType.Autolink:
                        string autoText = RestoreEscapedPunctuation(
                            Localization.BidiText
                                .StripSpoofingControls(inner.Trim()));
                        if (autoText.Length > 1 &&
                            autoText[0] == '<' &&
                            autoText[autoText.Length - 1] == '>')
                            autoText = autoText.Substring(1,
                                autoText.Length - 2);
                        // A bare URL copied from HTML carries
                        // "&amp;" between query parameters; only
                        // [text](url) destinations were decoded,
                        // so the autolink opened the literal
                        // "a=1&amp;b=2" query. Decode label and
                        // target alike (same unsafe-entity guard).
                        string autoDecoded =
                            DecodeLinkDestination(autoText);
                        string autoUrl = autoDecoded.IndexOf('@') >= 0 &&
                            autoDecoded.IndexOf("://",
                                StringComparison.Ordinal) < 0
                            ? "mailto:" + autoDecoded
                            : autoDecoded.StartsWith("www.",
                                StringComparison.OrdinalIgnoreCase)
                                ? "https://" + autoDecoded
                                : autoDecoded;
                        AddLink(inlines, autoDecoded, autoUrl, depth);
                        break;
                    case InlineMatchType.Link:
                        var lm = Link.Match(inner);
                        // Isolation ran on the raw markdown, so in a
                        // Persian paragraph the URL arrives wrapped
                        // in U+2066/U+2069 and TryCreate failed:
                        // every such link was dead and its URL
                        // vanished. Strip controls + <angle> form.
                        string url = Localization.BidiText
                            .StripSpoofingControls(
                                lm.Groups[2].Value.Trim());
                        if (url.Length > 1 && url[0] == '<' &&
                            url[url.Length - 1] == '>')
                            url = url.Substring(1, url.Length - 2);
                        AddLink(inlines, Localization.BidiText.StripSpoofingControls(lm.Groups[1].Value),
                            RestoreEscapedPunctuation(
                                DecodeLinkDestination(url)), depth);
                        break;
                }
                pos = m.Index + m.Length;
            }
            if (pos < text.Length)
                AddPlainRun(inlines, text.Substring(pos));
        }


        // One clickable-link path for [text](url) and autolinks:
        // scheme allowlist, target never silently lost, click
        // particle carries scheme+host only.
        private static void AddLink(
            System.Windows.Documents.InlineCollection inlines,
            string label, string url, int depth)
        {
            label = label ?? string.Empty;
            // Empty-label link/image: the URL itself is the
            // visible label, never an invisible clickable span.
            if (label.Length == 0) label = url;
            Uri uri;
            // Model output is untrusted: only web/mail links may
            // become clickable. file:, UNC paths, ms-* handlers
            // etc. would otherwise reach Process.Start with
            // UseShellExecute on a single deceptive click. The
            // SAME predicate as the launcher: credential,
            // metadata-host, hostless and prefilled-mailto links
            // rendered clickable but silently refused on click
            // (credentials even showed in the tooltip).
            if (!Util.ProcessLauncher.IsOpenable(url, out uri))
            {
                label = RestoreEscapedPunctuation(label);
                string cleanLabel = Localization.BidiText
                    .StripSpoofingControls(label);
                bool webOrMail = uri != null &&
                    (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(uri.Scheme, Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase));
                if (webOrMail)
                {
                    // Disclose host/address only: never echo
                    // embedded credentials or mail headers.
                    string shown = uri.Host.Length > 0
                        ? (string.Equals(uri.Scheme, Uri.UriSchemeMailto,
                               StringComparison.OrdinalIgnoreCase)
                            ? uri.UserInfo + "@" + uri.Host
                            : uri.Host)
                        : string.Empty;
                    if (shown.Length > 0 &&
                        cleanLabel.IndexOf(shown,
                            StringComparison.OrdinalIgnoreCase) < 0)
                        label = label + " (" + shown + ")";
                }
                else if (url.Length > 0 &&
                    !string.Equals(url, cleanLabel,
                        StringComparison.Ordinal))
                    // Never silently lose the target:
                    // relative/anchor/other-scheme links
                    // show "text (url)" as plain text.
                    label = label + " (" + url + ")";
                AddPlainRun(inlines, label);
                return;
            }
            var href = new System.Windows.Documents.Hyperlink()
            {
                Foreground = TryFindBrush("B.Link"),
                TextDecorations = TextDecorations.Underline
            };
            if (depth < 8)
                AddInlineCore(href.Inlines,
                    label, depth + 1, true);
            else
                AddPlainRun(href.Inlines, label);
            href.ToolTip = uri.AbsoluteUri;
            href.NavigateUri = uri;
            href.RequestNavigate += delegate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
            {
                // Click particle: scheme + host only,
                // never the full URL (path/query can
                // carry tokens from model output).
                bool opened = false;
                try
                {
                    if (e.Uri != null &&
                        (string.Equals(e.Uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(e.Uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(e.Uri.Scheme, Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase)))
                    {
                        opened = Util.ProcessLauncher.Open(e.Uri.AbsoluteUri);
                    }
                }
                catch (Exception ex)
                {
                    Logging.Logger.Error("ui",
                        "Markdown link open failed", ex);
                }
                Logging.RuntimeDiagnosticJournal.Ui(
                    "markdown_link_click",
                    "scheme=" + (e.Uri == null ? ""
                        : e.Uri.Scheme) +
                    ";host=" + (e.Uri == null ? ""
                        : e.Uri.Host) +
                    ";opened=" + opened);
                e.Handled = true;
            };
            inlines.Add(href);
            // Deceptive label ("[google.com](https://evil.example)"):
            // the tooltip alone is never seen on touch/keyboard, so
            // the real host/address is shown visibly after the link.
            string disclose = Localization.BidiText.DeceptiveLinkHost(
                RestoreEscapedPunctuation(label), url);
            if (disclose != null)
                AddPlainRun(inlines, " (" + disclose + ")");
        }

        private static string Strip(string s, int n) { return s.Length > 2 * n ? s.Substring(n, s.Length - 2 * n) : s; }

        private static void CollectMatches(List<MatchToken> list, MatchCollection ms, InlineMatchType type)
        {
            foreach (Match m in ms)
                list.Add(new MatchToken { Index = m.Index, Length = m.Length, Type = type });
        }

        // Autolink tokens shrink to the trimmed URL: trailing
        // sentence punctuation ("see https://x.y.") and an
        // unmatched closer ("(https://x.y)") stay plain text
        // after the link instead of joining the address.
        private static void CollectAutolinks(
            List<MatchToken> list, string text)
        {
            foreach (Match m in Autolink.Matches(text))
            {
                int length = m.Length;
                if (m.Groups[2].Success || m.Groups[3].Success)
                    length = TrimAutolinkTail(m.Value);
                list.Add(new MatchToken
                {
                    Index = m.Index,
                    Length = length,
                    Type = InlineMatchType.Autolink
                });
            }
        }

        private static int TrimAutolinkTail(string url)
        {
            int end = url.Length;
            while (end > 0)
            {
                char c = url[end - 1];
                // Persian/Unicode sentence punctuation abutting
                // a bare URL ("https://example.com\u060C") joined
                // the link and percent-encoded into a wrong page.
                if (".,;:!?'\u060C\u061B\u061F\u06D4\u201D\u2019\u00BB\u203A"
                        .IndexOf(c) >= 0) { end--; continue; }
                if (c == ')' || c == ']' || c == '}')
                {
                    char opener = c == ')' ? '(' :
                                  c == ']' ? '[' : '{';
                    int opens = 0, closes = 0;
                    for (int k = 0; k < end; k++)
                    {
                        if (url[k] == opener) opens++;
                        else if (url[k] == c) closes++;
                    }
                    if (closes > opens) { end--; continue; }
                }
                break;
            }
            return end;
        }

        private const string EscapablePunctuation =
            "\\`*_{}[]()#+-.!|~><&\"'$:;/=?@%^,";

        // One past the last placeholder: marks the NEXT char as a
        // literal placeholder-range char from the source text.
        // Without it, a literal U+E100.. in model text was restored
        // into punctuation (silent corruption), even when the text
        // contained no backslash escape at all.
        private static char LiteralPlaceholderMarker
        {
            get { return (char)('\uE100' + EscapablePunctuation.Length); }
        }

        private static bool HasPlaceholderChar(string text)
        {
            foreach (char c in text)
                if (c >= '\uE100' && c <= LiteralPlaceholderMarker)
                    return true;
            return false;
        }

        private static string ProtectEscapedPunctuation(string text)
        {
            if (text.IndexOf('\\') < 0 &&
                !HasPlaceholderChar(text)) return text;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '\uE100' && c <= LiteralPlaceholderMarker)
                {
                    sb.Append(LiteralPlaceholderMarker);
                    sb.Append(c);
                    continue;
                }
                if (c == '\\' && i + 1 < text.Length)
                {
                    int idx = EscapablePunctuation
                        .IndexOf(text[i + 1]);
                    if (idx >= 0)
                    {
                        sb.Append((char)('\uE100' + idx));
                        i++;
                        continue;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string RestoreEscapedPunctuation(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == LiteralPlaceholderMarker &&
                    i + 1 < text.Length &&
                    text[i + 1] >= '\uE100' &&
                    text[i + 1] <= LiteralPlaceholderMarker)
                {
                    sb.Append(text[i + 1]);
                    i++;
                    continue;
                }
                int idx = c - '\uE100';
                sb.Append(idx >= 0 &&
                    idx < EscapablePunctuation.Length
                    ? EscapablePunctuation[idx] : c);
            }
            return sb.ToString();
        }

        // &amp; / &lt; / &#39; in model prose showed raw. Plain
        // text only: code spans and URLs keep their literal
        // bytes. Decode before restoring escapes so \&amp;
        // stays the literal text "&amp;".
        // Segment-wise, never whole-string: decoding ran AFTER
        // BidiText.ForUi stripped spoofing controls, so
        // "&#x202E;" decoded into a live RLO in the bubble,
        // "&#x2066;" into an unbalanced isolate, "&#0;" into
        // a NUL and "&#xE100;" into an escape placeholder that
        // RestoreEscapedPunctuation then turned into "\". An
        // entity resolving to a format/control/surrogate/
        // private-use/unassigned char stays literal text.
        private static readonly Regex EntityPattern = new Regex(
            @"&(?:#[0-9]{1,7}|#[xX][0-9A-Fa-f]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});",
            RegexOptions.Compiled);

        // CommonMark decodes entities in link destinations:
        // "[report](https://e.com/?a=1&amp;b=2)" opened the
        // query "a=1&amp;b=2". Same unsafe-entity guard as
        // prose, plus whitespace/control can never be decoded
        // into a destination (&#32; would split the URL).
        private static string DecodeLinkDestination(string url)
        {
            if (url.IndexOf('&') < 0) return url;
            return EntityPattern.Replace(url, m =>
            {
                string decoded;
                try
                {
                    decoded = System.Net.WebUtility
                        .HtmlDecode(m.Value);
                }
                catch { return m.Value; }
                if (decoded == m.Value ||
                    IsUnsafeDecodedEntity(decoded))
                    return m.Value;
                foreach (char c in decoded)
                    if (c <= ' ' || c == 0x7f) return m.Value;
                return decoded;
            });
        }

        private static string DecodePlainEntities(string text)
        {
            if (text.IndexOf('&') < 0) return text;
            return EntityPattern.Replace(text, m =>
            {
                string decoded;
                try
                {
                    decoded = System.Net.WebUtility
                        .HtmlDecode(m.Value);
                }
                catch { return m.Value; }
                if (decoded == m.Value) return m.Value;
                return IsUnsafeDecodedEntity(decoded)
                    ? m.Value : decoded;
            });
        }

        private static bool IsUnsafeDecodedEntity(string decoded)
        {
            for (int i = 0; i < decoded.Length; i++)
            {
                char c = decoded[i];
                // ZWNJ/ZWJ are Persian orthography, and tab /
                // newline are honest whitespace (&Tab;,
                // &NewLine; becomes a LineBreak below).
                if (c == '\u200C' || c == '\u200D' ||
                    c == '\t' || c == '\n') continue;
                if (char.IsControl(c)) return true;
                var category = System.Globalization
                    .CharUnicodeInfo.GetUnicodeCategory(decoded, i);
                if (category ==
                        System.Globalization.UnicodeCategory.Format ||
                    category ==
                        System.Globalization.UnicodeCategory.Surrogate ||
                    category ==
                        System.Globalization.UnicodeCategory.PrivateUse ||
                    category == System.Globalization
                        .UnicodeCategory.OtherNotAssigned)
                    return true;
                if (char.IsHighSurrogate(c) &&
                    i + 1 < decoded.Length &&
                    char.IsLowSurrogate(decoded[i + 1])) i++;
            }
            return false;
        }

        private static void AddPlainRun(
            System.Windows.Documents.InlineCollection inlines,
            string text)
        {
            if (text.Length == 0) return;
            // '\n' is a hard break (JoinParagraphLines / decoded
            // &NewLine;): a real LineBreak inline, not a raw
            // newline inside a Run.
            string[] parts = text.Split('\n');
            for (int k = 0; k < parts.Length; k++)
            {
                if (k > 0) inlines.Add(new LineBreak());
                if (parts[k].Length == 0) continue;
                inlines.Add(new Run(RestoreEscapedPunctuation(
                    DecodePlainEntities(parts[k]))));
            }
        }

        internal static Brush TryFindBrush(string key)
        {
            try
            {
                object v = _renderDocument != null ? _renderDocument.TryFindResource(key) : null;
                if (v is Brush) return (Brush)v;
            }
            catch { }
            return key.Contains("Border") ? Brushes.LightGray : Brushes.Black;
        }

        private enum InlineMatchType { Code, Bold, BoldItalic, Italic, Strike, Link, Autolink }

        private sealed class MatchToken
        {
            public int Index;
            public int Length;
            public InlineMatchType Type;
        }
    }

    /// <summary>Very small, deterministic syntax highlighter for the code blocks.</summary>
    public static class CodeHighlighter
    {
        private static readonly string[] CsKeywords =
            { "public", "private", "internal", "protected", "static", "void", "class", "new", "return", "if", "else", "for", "foreach", "while", "var", "int", "string", "bool", "double", "null", "true", "false", "async", "await", "using", "namespace", "this" };
        private static readonly string[] PyKeywords =
            { "def", "class", "if", "elif", "else", "for", "while", "import", "from", "return", "True", "False", "None", "and", "or", "not", "in", "is" };
        private static readonly string[] JsKeywords =
            { "const", "let", "var", "function", "return", "if", "else", "for", "while", "new", "class", "async", "await", "true", "false", "null", "=>", "import", "export" };
        private static readonly string[] VbKeywords =
            { "Sub", "End", "Function", "Dim", "As", "Set", "If", "Then", "Else", "ElseIf", "For", "Next", "Do", "Loop", "While", "Wend", "Select", "Case", "With", "Public", "Private", "Const", "ByVal", "ByRef", "Optional", "Exit", "Return", "True", "False", "Nothing", "And", "Or", "Not", "New" };
        private static readonly string[] ShKeywords =
            { "if", "then", "else", "elif", "fi", "for", "while", "do", "done", "case", "esac", "function", "return", "local", "export", "echo", "param", "foreach", "in", "switch", "try", "catch", "finally" };
        private static readonly string[] SqlKeywords =
            { "SELECT", "FROM", "WHERE", "JOIN", "LEFT", "INNER", "GROUP", "BY", "ORDER", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "TABLE", "AS", "ON", "AND", "OR", "NOT", "NULL" };

        public static void Highlight(Paragraph p, string code, string lang, bool isExcel)
        {
            string[] keywords;
            switch ((lang ?? "").ToLowerInvariant())
            {
                case "cs":
                case "csharp":
                case "c#": keywords = CsKeywords; break;
                case "py":
                case "python": keywords = PyKeywords; break;
                case "js":
                case "javascript":
                case "ts":
                case "typescript": keywords = JsKeywords; break;
                case "sql": keywords = SqlKeywords; break;
                // VBA is the Office-native fence tag models emit;
                // shell/PowerShell likewise. Both rendered plain.
                case "vb":
                case "vba":
                case "vbnet": keywords = VbKeywords; break;
                case "sh":
                case "bash":
                case "zsh":
                case "ps1":
                case "powershell":
                case "pwsh": keywords = ShKeywords; break;
                case "java":
                case "cpp":
                case "c++":
                case "c":
                case "go":
                case "rust":
                case "rs":
                case "php": keywords = CsKeywords; break;
                default: keywords = null; break;
            }

            if (isExcel || keywords == null)
            {
                // Monospace render; for Excel formulas highlight the leading = and function names.
                string[] plainLines = code.Split('\n');
                for (int n = 0; n < plainLines.Length; n++)
                {
                    bool isLastLine = n == plainLines.Length - 1;
                    AppendFormulaOrPlain(p,
                        plainLines[n].TrimEnd('\r'), isExcel,
                        isLastLine);
                }
                return;
            }

            // "python" is the common fence tag; only "py" was recognised,
            // so Python # comments rendered as code. The comment token
            // inside a string literal ("https://...") is not a comment.
            string langNorm = (lang ?? "").ToLowerInvariant();
            bool isVb = langNorm == "vb" || langNorm == "vba" ||
                        langNorm == "vbnet";
            // SQL comments are "--", not the "//" default:
            // they rendered as code and their words highlighted.
            string commentToken =
                (langNorm == "py" || langNorm == "python" ||
                 langNorm == "sh" || langNorm == "bash" ||
                 langNorm == "zsh" || langNorm == "ps1" ||
                 langNorm == "powershell" || langNorm == "pwsh")
                ? "#" : isVb ? "'"
                : (langNorm == "sql") ? "--" : "//";
            // VBA strings use only double quotes; treating its
            // apostrophe as a string opener swallowed the
            // comment token itself. SQL/VBA keywords are
            // case-insensitive ("select"/"dim" unhighlighted).
            string quoteChars = isVb ? "\"" : "\"'";
            bool ignoreCase = isVb || langNorm == "sql";
            string[] codeLines = code.Split('\n');
            for (int n = 0; n < codeLines.Length; n++)
            {
                string line = codeLines[n].TrimEnd('\r');
                int commentIdx = IndexOfComment(line, commentToken, quoteChars);
                string codePart = commentIdx >= 0 ? line.Substring(0, commentIdx) : line;
                AppendKeywords(p, codePart, keywords, ignoreCase);
                if (commentIdx >= 0)
                    p.Inlines.Add(new Run(line.Substring(commentIdx)) { Foreground = MarkdownRenderer.TryFindBrush("B.CodeComment"), FontFamily = Mono() });
                // No trailing blank line after the last code line.
                bool isLastLine = n == codeLines.Length - 1;
                if (!isLastLine)
                    p.Inlines.Add(new Run(Environment.NewLine) { FontFamily = Mono() });
            }
        }

        private static FontFamily Mono() { return new FontFamily("Consolas, Courier New"); }

        // First comment token outside any string literal, or
        // -1. quoteChars is per-language (VBA: double only).
        private static int IndexOfComment(string line, string token,
            string quoteChars)
        {
            char quote = '\0';
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quote != '\0')
                {
                    if (c == '\\') i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (quoteChars.IndexOf(c) >= 0)
                {
                    // An unterminated quote is not a string
                    // opener: Rust lifetimes (&'a str) and
                    // apostrophes (don't) swallowed the comment
                    // token for the rest of the line.
                    bool closes = false;
                    for (int k = i + 1; k < line.Length; k++)
                    {
                        if (line[k] == '\\') { k++; continue; }
                        if (line[k] == c) { closes = true; break; }
                    }
                    if (closes) quote = c;
                    continue;
                }
                if (i + token.Length <= line.Length
                    && string.CompareOrdinal(line, i, token, 0, token.Length) == 0)
                    return i;
            }
            return -1;
        }

        private static readonly Regex StringOrNumber = new Regex(
            "\"(?:\\\\.|[^\"\\\\])*\"|'[^'\\n]*'|(?<![\\w.])\\d+(?:\\.\\d+)?(?![\\w])",
            RegexOptions.Compiled);

        private static void AppendKeywords(Paragraph p, string line, string[] keywords,
            bool ignoreCase)
        {
            int pos = 0;
            var tokens = new List<KeyValuePair<int, int>>();
            var brushes = new Dictionary<int, string>();
            foreach (Match m in StringOrNumber.Matches(line))
            {
                tokens.Add(new KeyValuePair<int, int>(m.Index, m.Length));
                brushes[m.Index] = (m.Value[0] == '"' || m.Value[0] == '\'')
                    ? "B.CodeString" : "B.CodeNumber";
            }
            foreach (string kw in keywords)
            {
                int start = 0;
                while (true)
                {
                    int idx = line.IndexOf(kw, start,
                        ignoreCase
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal);
                    if (idx < 0) break;
                    // '_' is a word char: "my_class" highlighted
                    // its "class" tail as a keyword.
                    bool boundaryLeft = idx == 0 ||
                        (!char.IsLetterOrDigit(line[idx - 1]) &&
                         line[idx - 1] != '_');
                    bool boundaryRight = idx + kw.Length >= line.Length ||
                        (!char.IsLetterOrDigit(line[idx + kw.Length]) &&
                         line[idx + kw.Length] != '_');
                    if (boundaryLeft && boundaryRight) tokens.Add(new KeyValuePair<int, int>(idx, kw.Length));
                    start = idx + kw.Length;
                }
            }
            tokens.Sort((a, b) => a.Key.CompareTo(b.Key));
            int lastEnd = -1;
            var accepted = new List<KeyValuePair<int, int>>();
            foreach (var t in tokens)
            {
                if (t.Key >= lastEnd) { accepted.Add(t); lastEnd = t.Key + t.Value; }
            }

            foreach (var t in accepted)
            {
                if (t.Key > pos) AppendPlain(p, line.Substring(pos, t.Key - pos));
                string brushKey;
                if (!brushes.TryGetValue(t.Key, out brushKey))
                    brushKey = "B.CodeKeyword";
                p.Inlines.Add(new Run(line.Substring(t.Key, t.Value))
                {
                    Foreground = MarkdownRenderer.TryFindBrush(brushKey),
                    FontFamily = Mono()
                });
                pos = t.Key + t.Value;
            }
            if (pos < line.Length) AppendPlain(p, line.Substring(pos));
        }

        private static void AppendPlain(Paragraph p, string s)
        {
            if (s.Length == 0) return;
            p.Inlines.Add(new Run(s) { FontFamily = Mono(), Foreground = MarkdownRenderer.TryFindBrush("B.Foreground") });
        }

        private static void AppendFormulaOrPlain(Paragraph p, string line, bool isExcel, bool isLastLine)
        {
            if (isExcel && line.TrimStart().StartsWith("="))
            {
                int paren = line.IndexOf('(');
                if (paren > 1)
                {
                    p.Inlines.Add(new Run(line.Substring(0, paren)) { Foreground = MarkdownRenderer.TryFindBrush("B.CodeKeyword"), FontFamily = Mono() });
                    p.Inlines.Add(new Run(line.Substring(paren)) { FontFamily = Mono(), Foreground = MarkdownRenderer.TryFindBrush("B.Foreground") });
                }
                else
                {
                    p.Inlines.Add(new Run(line) { FontFamily = Mono(), Foreground = MarkdownRenderer.TryFindBrush("B.CodeKeyword") });
                }
            }
            else
            {
                p.Inlines.Add(new Run(line) { FontFamily = Mono(), Foreground = MarkdownRenderer.TryFindBrush("B.Foreground") });
            }
            if (!isLastLine)
                p.Inlines.Add(new Run(Environment.NewLine) { FontFamily = Mono() });
        }
    }
}
