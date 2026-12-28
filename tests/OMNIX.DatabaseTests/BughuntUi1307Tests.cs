using System;
using System.IO;

// Lane UI/installer/localization bug hunt 2026-12-24 13:07 Kabul
// (base 444bc39 ui1207 + finished ui1237 dirty work): fresh
// particles. Source contracts for WPF/installer surfaces that
// cannot run on Linux.
internal static class BughuntUi1307Tests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static bool Has(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal) >= 0;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1307: repo root found");
        if (root == null) return;
        string md = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string iss = Read(root, "installer/installer.iss");
        string enXml = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string faXml = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // GFM tables need no leading/trailing pipe: "a | b" over
        // "--- | ---" rendered as prose with raw pipes because
        // header, separator and rows all demanded a leading '|'.
        check(Has(md, "var headerCells = line.IndexOf('|') >= 0") &&
              Has(md, "if (row.IndexOf('|') < 0 && columns > 1)"),
            "ui1307: GFM table without leading pipe renders");

        // Models emit ~~~ fences and indent fences inside lists;
        // only a column-0 ``` opened a code block, so code
        // rendered as prose with the fences showing.
        check(Has(md, "TryFence(line, out fenceChar, out fenceLang,") &&
              Has(md, "IsFenceClose(lines[i], fenceChar, fenceLength)") &&
              Has(md, "(c != '`' && c != '~')"),
            "ui1307: tilde and indented code fences open blocks");

        // A lone CR (some providers/tools) was never normalized:
        // the whole answer became one line and no block rule
        // (heading/fence/table/list) could match.
        check(Has(md, ".Replace('\\r', '\\n')"),
            "ui1307: lone CR normalized before block parsing");

        // "- -" (two dashes) passed as a horizontal rule although
        // the rule requires 3+ rule characters.
        check(Has(md, "return ruleChars >= 3;"),
            "ui1307: horizontal rule needs 3+ rule characters");

        // Bidi isolation ran on raw markdown: in a Persian
        // paragraph the link URL arrived wrapped in U+2066/2069,
        // TryCreate failed, link dead + URL vanished. Inline code
        // carried isolates into selection-copy too.
        check(Has(md, "StripSpoofingControls(") &&
              Has(md, "lm.Groups[2].Value.Trim()"),
            "ui1307: Persian-paragraph link URL stripped of isolates");

        // Nested formatting showed literal syntax: **[docs](url)**
        // was bold raw markdown, **bold *italic* bold** no bold.
        check(Has(md, "AddInlineCore(span.Inlines, spanInner,") &&
              Has(md, @"\*\*(?!\s)([^*]+(?:\*(?!\*)[^*]*)*?)(?<!\s)\*\*"),
            "ui1307: nested inline formatting recurses");

        // Escaped pipe split cells and row tail past header width
        // dropped silently.
        check(Has(md, "\\uE000") &&
              Has(md, "int cols = Math.Min(widest, 32);"),
            "ui1307: escaped pipes and widest-row table width");

        // Markdown path had no block cap: ~30k blocks inside the
        // char cap froze layout (plain path already capped).
        check(Has(md, "doc.Blocks.Count + _sharedQuoteBlocks"),
            "ui1307: markdown render block-capped with note");

        // Four-backtick fence wrapping ``` examples rejected;
        // closing run must be at least the opening length.
        check(Has(md, "run >= openingLength"),
            "ui1307: fence run length tracked");

        // Angle-bracket/image/other-scheme links lost target or
        // showed a literal '!'.
        check(Has(md, @"(?<!\\)!?\[") &&
              Has(md, "label = label + \" (\" + url + \")\";"),
            "ui1307: link target never silently lost");

        // Stale x/y Working summary resurrected on fa/en switch
        // over newer status (never cleared).
        check(Has(settings,
              "_lastTestWorking = null; TestResultText.Text = \"\";"),
            "ui1307: stale test summary cleared with status");

        // Revealed API key could not be re-masked while busy.
        check(Has(settings, "ApiKeyEyeButton.IsEnabled = true;"),
            "ui1307: eye toggle usable while busy");

        // Test cap silently hid untested models.
        check(Has(settings, "S.Settings.TestedFirstOf") &&
              Has(settings, "ModelVerificationState.Unknown") &&
              Has(enXml, "S.Settings.TestedFirstOf") &&
              Has(faXml, "S.Settings.TestedFirstOf"),
            "ui1307: truncated model test announced fa/en");

        // Killed upgrade orphaned dropped payload files forever:
        // previous manifest was in-memory only.
        check(Has(iss, "OMNIX-payload-manifest.pending.txt"),
            "ui1307: pending payload manifest survives killed upgrade");
    }
}
