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

        [ThreadStatic] private static FlowDocument _renderDocument;
        private static readonly Regex InlineCode = new Regex("`([^`]+)`", RegexOptions.Compiled);
        private static readonly Regex BoldItalic = new Regex(@"\*\*\*([^*]+)\*\*\*", RegexOptions.Compiled);
        private static readonly Regex Bold = new Regex(@"\*\*([^*]+(?:\*(?!\*)[^*]*)*)\*\*", RegexOptions.Compiled);
        private static readonly Regex Italic = new Regex(@"(?<!\*)\*([^*\n]+)\*(?!\*)", RegexOptions.Compiled);
        private static readonly Regex UnderscoreItalic = new Regex(@"(?<![\w])_([^_\n]+)_(?![\w])", RegexOptions.Compiled);
        private static readonly Regex Strike = new Regex(@"~~([^~\n]+)~~", RegexOptions.Compiled);
        // Bounded + no nested '[': unbounded, "[[[[...a" or "[a](b[a](b"
        // retries the negated classes to end-of-paragraph per '['
        // (quadratic inside the 120k markdown cap, on the UI thread).
        // Over-long link text/URLs render as literal text instead.
        // Balanced parens in the URL (Wikipedia-style) and an
        // optional "title": stopping at the first ')' opened a
        // truncated wrong page plus a stray literal ')'.
        private static readonly Regex Link = new Regex(@"!?\[([^\[\]]{1,500})\]\(([^()\s]{1,2048}(?:\([^()\s]{0,512}\)[^()\s]{0,512}){0,4})(?:\s+""[^""\n]{0,200}"")?\)", RegexOptions.Compiled);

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
                if (doc.Blocks.Count >= MaxPlainRenderBlocks)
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
                    i += 2;
                    var rows = new List<string[]>();
                    while (i < lines.Length &&
                           lines[i].IndexOf('|') >= 0 &&
                           lines[i].Trim().Length > 0)
                    {
                        rows.Add(SplitRow(lines[i]));
                        i++;
                    }
                    doc.Blocks.Add(BuildTable(doc, header, rows));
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
                        AddInlineRuns(p, trimmed.Substring(level).Trim());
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

                if (trimmed.StartsWith("> "))
                {
                    // Consecutive quote lines are one quote block.
                    var quoteLines = new List<string> { trimmed.Substring(2) };
                    i++;
                    while (i < lines.Length && lines[i].TrimStart().StartsWith("> "))
                    {
                        quoteLines.Add(lines[i].TrimStart().Substring(2));
                        i++;
                    }
                    string quote = string.Join(" ", quoteLines);
                    bool rtl = BlockDirection(doc, quote) == FlowDirection.RightToLeft;
                    var p = new Paragraph
                    {
                        // Bar + indent on the reading-start side: left in
                        // English, right in Persian (margins are physical
                        // in WPF and do not mirror with FlowDirection).
                        Margin = rtl ? new Thickness(0, 2, 10, 2)
                                     : new Thickness(10, 2, 0, 2),
                        Padding = rtl ? new Thickness(0, 2, 6, 2)
                                      : new Thickness(6, 2, 0, 2),
                        LineHeight = BodyLineHeight,
                        BorderBrush = TryFindBrush("B.Accent"),
                        BorderThickness = rtl ? new Thickness(0, 0, 2, 0)
                                              : new Thickness(2, 0, 0, 0),
                        FlowDirection = rtl ? FlowDirection.RightToLeft
                                            : FlowDirection.LeftToRight
                    };
                    AddInlineRuns(p, quote);
                    doc.Blocks.Add(p);
                    continue;
                }

                // Bullet list, with nesting from leading indent (2 spaces per level).
                if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
                {
                    int indent = Math.Min(3, (line.Length - trimmed.Length) / 2);
                    string item = trimmed.Substring(2);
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
                    if (item.StartsWith("[ ] ")) { marker = "☐  "; item = item.Substring(4); }
                    else if (item.StartsWith("[x] ") || item.StartsWith("[X] ")) { marker = "☑  "; item = item.Substring(4); }
                    p.Inlines.Add(new Run(marker) { Foreground = TryFindBrush("B.Accent") });
                    AddInlineRuns(p, item);
                    doc.Blocks.Add(p);
                    i++;
                    continue;
                }

                var numbered = NumberedItem.Match(trimmed);
                if (numbered.Success)
                {
                    int indent = Math.Min(3, (line.Length - trimmed.Length) / 2);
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
                    p.Inlines.Add(new Run(numbered.Value.Trim() + "  ") { Foreground = TryFindBrush("B.Accent") });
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

                // Paragraph (merge consecutive lines)
                var paraLines = new List<string> { line };
                i++;
                while (i < lines.Length)
                {
                    string nx = lines[i];
                    if (nx.TrimStart().Length == 0 || IsBlockStart(nx)) break;
                    paraLines.Add(nx);
                    i++;
                }
                string paraText = string.Join(" ", paraLines);
                var bodyPara = new Paragraph
                {
                    Margin = new Thickness(0, 2, 0, 2),
                    LineHeight = BodyLineHeight,
                    FlowDirection = BlockDirection(doc, paraText)
                };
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
            lang = info;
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
                else if (ch != ' ') return false;
            }
            return ruleChars >= 3;
        }

        private static bool IsBlockStart(string line)
        {
            string t = line.TrimStart();
            char fc; string fl; int fr;
            return t.StartsWith("#") || TryFence(line, out fc, out fl, out fr) || t.StartsWith("> ") ||
                   t.StartsWith("- ") || t.StartsWith("* ") || t.StartsWith("• ") ||
                   t.StartsWith("|") || IsHorizontalRule(t) ||
                   NumberedItem.IsMatch(t);
        }

        // "1. ", "12) ", "۱. ", "۱۲) " — Latin and Persian digits.
        private static readonly Regex NumberedItem = new Regex(
            @"^([0-9]{1,3}|[\u06F0-\u06F9]{1,3})[.)]\s+",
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
            string[] cells = t.Replace("\\|", "\uE000").Split('|');
            for (int k = 0; k < cells.Length; k++)
                cells[k] = cells[k].Replace("\uE000", "|");
            return cells;
        }

        private static Table BuildTable(FlowDocument doc, string[] header, List<string[]> rows)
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
            foreach (string h in header.Take(cols))
            {
                var hp = new Paragraph { Margin = new Thickness(0), LineHeight = 18, FontWeight = FontWeights.Bold, FontSize = 11.5,
                    FlowDirection = BlockDirection(doc, h) };
                AddInlineRuns(hp, h.Trim());
                var cell = new TableCell(hp) { Padding = new Thickness(4, 3, 4, 3) };
                headerRow.Cells.Add(cell);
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
            string text, int depth)
        {
            int pos = 0;
            var matches = new List<MatchToken>();

            CollectMatches(matches, InlineCode.Matches(text), InlineMatchType.Code);
            CollectMatches(matches, Link.Matches(text), InlineMatchType.Link);
            CollectMatches(matches, BoldItalic.Matches(text), InlineMatchType.BoldItalic);
            CollectMatches(matches, Bold.Matches(text), InlineMatchType.Bold);
            CollectMatches(matches, Strike.Matches(text), InlineMatchType.Strike);
            CollectMatches(matches, Italic.Matches(text), InlineMatchType.Italic);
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
                    inlines.Add(new Run(text.Substring(pos, m.Index - pos)));

                string inner = text.Substring(m.Index, m.Length);
                switch (m.Type)
                {
                    case InlineMatchType.Code:
                        inlines.Add(new Run(
                            Localization.BidiText.StripSpoofingControls(
                                Strip(inner, 1)))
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
                                depth + 1);
                        else
                            span.Inlines.Add(new Run(spanInner));
                        inlines.Add(span);
                        break;
                    case InlineMatchType.Link:
                        var lm = Link.Match(inner);
                        // Isolation ran on the raw markdown, so in a
                        // Persian paragraph the URL arrives wrapped
                        // in U+2066/U+2069 (and ForUi isolation can
                        // land INSIDE the URL) and TryCreate failed:
                        // every such link was dead and its URL
                        // vanished. Strip controls from URL + label
                        // before parsing, plus the <angle> form.
                        string url = Localization.BidiText
                            .StripSpoofingControls(
                                lm.Groups[2].Value.Trim()).Trim();
                        if (url.Length > 1 && url[0] == '<' &&
                            url[url.Length - 1] == '>')
                            url = url.Substring(1, url.Length - 2).Trim();
                        string label = Localization.BidiText
                            .StripSpoofingControls(lm.Groups[1].Value);
                        Uri uri;
                        // Model output is untrusted: only web/mail links may
                        // become clickable. file:, UNC paths, ms-* handlers
                        // etc. would otherwise reach Process.Start with
                        // UseShellExecute on a single deceptive click.
                        if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                            !(string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(uri.Scheme, Uri.UriSchemeMailto, StringComparison.OrdinalIgnoreCase)))
                        {
                            // Never silently lose the target:
                            // relative/anchor/other-scheme links
                            // show "text (url)" as plain text.
                            if (url.Length > 0 &&
                                !string.Equals(url, label,
                                    StringComparison.Ordinal))
                                label = label + " (" + url + ")";
                            inlines.Add(new Run(label));
                            break;
                        }
                        var href = new System.Windows.Documents.Hyperlink()
                        {
                            Foreground = TryFindBrush("B.Link"),
                            TextDecorations = TextDecorations.Underline
                        };
                        if (depth < 8)
                            AddInlineCore(href.Inlines,
                                lm.Groups[1].Value, depth + 1);
                        else
                            href.Inlines.Add(
                                new Run(lm.Groups[1].Value));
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
                        break;
                }
                pos = m.Index + m.Length;
            }
            if (pos < text.Length)
                inlines.Add(new Run(text.Substring(pos)));
        }

        private static string Strip(string s, int n) { return s.Length > 2 * n ? s.Substring(n, s.Length - 2 * n) : s; }

        private static void CollectMatches(List<MatchToken> list, MatchCollection ms, InlineMatchType type)
        {
            foreach (Match m in ms)
                list.Add(new MatchToken { Index = m.Index, Length = m.Length, Type = type });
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

        private enum InlineMatchType { Code, Bold, BoldItalic, Italic, Strike, Link }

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
                default: keywords = null; break;
            }

            if (isExcel || keywords == null)
            {
                // Monospace render; for Excel formulas highlight the leading = and function names.
                foreach (string line in code.Split('\n'))
                {
                    AppendFormulaOrPlain(p, line.TrimEnd('\r'), isExcel);
                }
                return;
            }

            // "python" is the common fence tag; only "py" was recognised,
            // so Python # comments rendered as code. The comment token
            // inside a string literal ("https://...") is not a comment.
            string langNorm = (lang ?? "").ToLowerInvariant();
            string commentToken = (langNorm == "py" || langNorm == "python")
                ? "#" : "//";
            foreach (string rawLine in code.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                int commentIdx = IndexOfComment(line, commentToken);
                string codePart = commentIdx >= 0 ? line.Substring(0, commentIdx) : line;
                AppendKeywords(p, codePart, keywords);
                if (commentIdx >= 0)
                    p.Inlines.Add(new Run(line.Substring(commentIdx)) { Foreground = MarkdownRenderer.TryFindBrush("B.CodeComment"), FontFamily = Mono() });
                p.Inlines.Add(new Run(Environment.NewLine) { FontFamily = Mono() });
            }
        }

        private static FontFamily Mono() { return new FontFamily("Consolas, Courier New"); }

        // First comment token outside any '...'/"..." literal, or -1.
        private static int IndexOfComment(string line, string token)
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
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (i + token.Length <= line.Length
                    && string.CompareOrdinal(line, i, token, 0, token.Length) == 0)
                    return i;
            }
            return -1;
        }

        private static readonly Regex StringOrNumber = new Regex(
            "\"(?:\\\\.|[^\"\\\\])*\"|'[^'\\n]*'|(?<![\\w.])\\d+(?:\\.\\d+)?(?![\\w])",
            RegexOptions.Compiled);

        private static void AppendKeywords(Paragraph p, string line, string[] keywords)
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
                    int idx = line.IndexOf(kw, start, StringComparison.Ordinal);
                    if (idx < 0) break;
                    bool boundaryLeft = idx == 0 || !char.IsLetterOrDigit(line[idx - 1]);
                    bool boundaryRight = idx + kw.Length >= line.Length || !char.IsLetterOrDigit(line[idx + kw.Length]);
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

        private static void AppendFormulaOrPlain(Paragraph p, string line, bool isExcel)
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
            p.Inlines.Add(new Run(Environment.NewLine) { FontFamily = Mono() });
        }
    }
}
